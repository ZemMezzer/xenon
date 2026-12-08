using System.Reflection;
using System.Text.Json;
using Xenon.Compiler.Text;
using Xenon.Compiler;
using Xenon.Compiler.Libraries;
using Xenon.Compiler.Diagnostics;
using Xenon.ProjectSystem;
using Xenon.LanguageServer.Protocol;
using Xenon.LanguageServer.Text;

namespace Xenon.LanguageServer.Tests;

public sealed class CoreIntelligenceTests
{
    [Fact]
    public async Task LanguageServerProjectSnapshotLoadsOnlyXelibMetadataBodies()
    {
        using var directory = new TestDirectory();
        directory.Write("src/main.xe",
            "using Library; namespace App; int Main() { return Identity<int>(42); }");
        string projectPath = directory.Write("App.xeproj", """
            [project]
            name = "App"
            type = "executable"
            [source]
            root = "src"
            [libraries]
            libraries = ["Library.xelib"]
            """);
        Compilation library = Compilation.Create(SourceText.From(
            "namespace Library; public T Identity<T>(T value) { return move value; }", "library.xe"));
        File.WriteAllBytes(directory.PathOf("Library.xelib"),
            XelibWriter.Write(library, new XelibWriteOptions("Library")));

        WorkspaceDiscoveryResult discovered = WorkspaceDiscovery.Discover(projectPath, null, null);
        using Workspace workspace = discovered.Workspace!;
        Compilation toolingCompilation = await workspace.CurrentSnapshot.RootProject.GetCompilationAsync();
        LibraryCompilationReference reference = Assert.IsType<LibraryCompilationReference>(
            Assert.Single(toolingCompilation.References));

        Assert.Empty(reference.ImplementationFunctions);
        Assert.False(toolingCompilation.HasErrors, string.Join(Environment.NewLine,
            toolingCompilation.Diagnostics.Select(item => item.Message)));
    }

    [Fact]
    public async Task ReferencedXelibDocumentationReloadsAfterWatchedFileChange()
    {
        const string appSource = "using Library; namespace App; int Main() { Value(); Val }";
        using var directory = new TestDirectory();
        string sourcePath = directory.Write("src/main.xe", appSource);
        string projectPath = directory.Write("App.xeproj", """
            [project]
            name = "App"
            type = "executable"
            [source]
            root = "src"
            [libraries]
            libraries = ["Library.xelib"]
            """);
        string libraryPath = directory.PathOf("Library.xelib");
        WriteLibrary("First documentation.");

        string uri = DocumentUri.FromPath(sourcePath).AbsoluteUri;
        await using var session = new LanguageServerSession((_, _) => Task.CompletedTask,
            diagnosticDebounce: TimeSpan.Zero);
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(new
        {
            initializationOptions = new { workspacePath = projectPath },
        }), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        {
            textDocument = new { uri, version = 1, text = appSource },
        }), default);

        int call = appSource.IndexOf("Value()", StringComparison.Ordinal);
        JsonElement first = await RequestAtAsync(session, "textDocument/hover", uri, appSource, call);
        Assert.Contains("First documentation.", first.GetProperty("contents").GetProperty("value").GetString());
        int completionOffset = appSource.LastIndexOf("Val ", StringComparison.Ordinal) + 3;
        JsonElement completion = await RequestAtAsync(session, "textDocument/completion", uri,
            appSource, completionOffset);
        JsonElement completionItem = completion.GetProperty("items").EnumerateArray()
            .Single(candidate => candidate.GetProperty("label").GetString() == "Value");
        Assert.Contains("First documentation.", completionItem.GetProperty("documentation")
            .GetProperty("value").GetString());
        JsonElement signature = await RequestAtAsync(session, "textDocument/signatureHelp", uri,
            appSource, call + "Value(".Length);
        Assert.Contains("First documentation.", signature.GetProperty("signatures")[0]
            .GetProperty("documentation").GetProperty("value").GetString());

        WriteLibrary("Updated documentation.");
        await session.HandleNotificationAsync("workspace/didChangeWatchedFiles", LspTestProtocol.Json(new
        {
            changes = new[] { new { uri = DocumentUri.FromPath(libraryPath).AbsoluteUri, type = 2 } },
        }), default);
        JsonElement updated = await RequestAtAsync(session, "textDocument/hover", uri, appSource, call);
        Assert.Contains("Updated documentation.",
            updated.GetProperty("contents").GetProperty("value").GetString());

        void WriteLibrary(string documentation)
        {
            Compilation compilation = Compilation.Create(SourceText.From($$"""
                namespace Library;
                /// <summary>{{documentation}}</summary>
                public int Value() { return 42; }
                """, "library.xe"));
            File.WriteAllBytes(libraryPath,
                XelibWriter.Write(compilation, new XelibWriteOptions("Library")));
        }
    }

    [Fact]
    public async Task DocumentationIsSerializedInHoverCompletionAndSignatureHelp()
    {
        const string source = """
            namespace Example;
            /// <summary>Adds an item.</summary>
            /// <param name="value">The item to add.</param>
            /// <returns>The result.</returns>
            public int Add(int value) { return value; }
            void Use() { Add(1); Ad }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("docs.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = new LanguageServerSession((_, _) => Task.CompletedTask,
            diagnosticDebounce: TimeSpan.Zero);
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(new { rootUri = uri }), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        {
            textDocument = new { uri, version = 1, text = source },
        }), default);

        int call = source.IndexOf("Add(1)", StringComparison.Ordinal);
        JsonElement hover = await RequestAtAsync(session, "textDocument/hover", uri, source, call);
        Assert.Contains("Adds an item.", hover.GetProperty("contents").GetProperty("value").GetString());

        int completionOffset = source.LastIndexOf("Ad ", StringComparison.Ordinal) + 2;
        JsonElement completion = await RequestAtAsync(session, "textDocument/completion", uri, source,
            completionOffset);
        JsonElement item = completion.GetProperty("items").EnumerateArray()
            .Single(candidate => candidate.GetProperty("label").GetString() == "Add");
        Assert.Contains("Adds an item.", item.GetProperty("documentation").GetProperty("value").GetString());

        JsonElement signature = await RequestAtAsync(session, "textDocument/signatureHelp", uri, source,
            call + "Add(".Length);
        JsonElement information = signature.GetProperty("signatures")[0];
        Assert.Contains("Adds an item.", information.GetProperty("documentation").GetProperty("value").GetString());
        Assert.Equal("The item to add.", information.GetProperty("parameters")[0]
            .GetProperty("documentation").GetProperty("value").GetString());
    }

    [Fact]
    public async Task GenericTemplateSyntaxFlowsThroughHoverDefinitionCompletionAndSemanticTokens()
    {
        const string source = """
            namespace Game;
            template Contract { void Run(); }
            struct Box<T> where T : Contract { T value; }
            void Invoke<T>(T value) where T : Contract { value.Run(); value. }
            T Identity<T>(T value) { return value; }
            int UseIdentity() { return Identity<int>(1); }
            struct GenericBox<T> { public T value; public T Get() { return value; } }
            void UseBox(GenericBox<int> box) { box. }
            struct Pair<T> { public T first; }
            struct Container<T> { public Pair<T> pair; }
            void UseContainer(Container<int> container) { container. }
            void Test() { }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("templates.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = new LanguageServerSession((_, _) => Task.CompletedTask,
            diagnosticDebounce: TimeSpan.Zero);
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(new { rootUri = uri }), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        {
            textDocument = new { uri, version = 1, text = source },
        }), default);

        int fieldType = source.LastIndexOf("T value", StringComparison.Ordinal);
        JsonElement hover = await RequestAtAsync(session, "textDocument/hover", uri, source, fieldType);
        Assert.Contains("T", hover.GetProperty("contents").GetProperty("value").GetString());
        JsonElement definition = await RequestAtAsync(session, "textDocument/definition", uri, source, fieldType);
        Assert.Single(definition.EnumerateArray());

        foreach (var (token, forbidden) in new[] { ("template", "where"), ("where", "template") })
        {
            int position = source.IndexOf(token, StringComparison.Ordinal);
            JsonElement completion = await RequestAtAsync(session, "textDocument/completion", uri, source, position);
            var labels = completion.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("filterText").GetString()).ToArray();
            Assert.Contains(token, labels);
            Assert.DoesNotContain(forbidden, labels);
        }

        int genericMemberPosition = source.LastIndexOf("value.", StringComparison.Ordinal) + "value.".Length;
        JsonElement genericMemberCompletion = await RequestAtAsync(session, "textDocument/completion", uri,
            source, genericMemberPosition);
        string[] genericMemberLabels = genericMemberCompletion.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("filterText").GetString() ?? string.Empty).ToArray();
        Assert.Contains("Run", genericMemberLabels);

        int genericCall = source.LastIndexOf("Identity<int>", StringComparison.Ordinal);
        JsonElement genericCallHover = await RequestAtAsync(session, "textDocument/hover", uri, source, genericCall);
        Assert.Contains("Identity<int>", genericCallHover.GetProperty("contents").GetProperty("value").GetString());
        JsonElement genericCallDefinition = await RequestAtAsync(session, "textDocument/definition", uri, source,
            genericCall);
        Assert.Single(genericCallDefinition.EnumerateArray());

        int genericStructMemberPosition = source.LastIndexOf("box.", StringComparison.Ordinal) + "box.".Length;
        JsonElement genericStructCompletion = await RequestAtAsync(session, "textDocument/completion", uri,
            source, genericStructMemberPosition);
        string[] genericStructLabels = genericStructCompletion.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("filterText").GetString() ?? string.Empty).ToArray();
        Assert.Contains("value", genericStructLabels);
        Assert.Contains("Get", genericStructLabels);

        int nestedGenericPosition = source.LastIndexOf("container.", StringComparison.Ordinal) + "container.".Length;
        JsonElement nestedGenericCompletion = await RequestAtAsync(session, "textDocument/completion", uri,
            source, nestedGenericPosition);
        Assert.Contains(nestedGenericCompletion.GetProperty("items").EnumerateArray(), item =>
            item.GetProperty("filterText").GetString() == "pair");

        JsonElement semanticTokens = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        int[] data = semanticTokens.GetProperty("data").EnumerateArray().Select(item => item.GetInt32()).ToArray();
        Assert.Contains(data.Chunk(5), token => token[3] == 13); // typeParameter
        Assert.Contains(data.Chunk(5), token => token[3] == 2); // structural template uses interface coloring
    }

    [Fact]
    public async Task SameNamedGenericTypeAritiesRemainDistinctAcrossCoreLanguageFeatures()
    {
        const string source = """
            namespace Game;
            struct Function<TOut, TIn> { }
            struct Function<TOut, TIn1, TIn2> { }
            void Use(Function<int, int> unary, Function<int, int, int> binary) { }
            void Complete() { Fun }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("generic-arities.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = new LanguageServerSession((_, _) => Task.CompletedTask,
            diagnosticDebounce: TimeSpan.Zero);
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(new { rootUri = uri }), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        {
            textDocument = new { uri, version = 1, text = source },
        }), default);

        int unaryUse = source.IndexOf("Function<int, int> unary", StringComparison.Ordinal);
        int binaryUse = source.IndexOf("Function<int, int, int> binary", StringComparison.Ordinal);
        JsonElement unaryDefinition = await RequestAtAsync(session, "textDocument/definition", uri, source, unaryUse);
        JsonElement binaryDefinition = await RequestAtAsync(session, "textDocument/definition", uri, source, binaryUse);
        Assert.Equal(1, Assert.Single(unaryDefinition.EnumerateArray()).GetProperty("range")
            .GetProperty("start").GetProperty("line").GetInt32());
        Assert.Equal(2, Assert.Single(binaryDefinition.EnumerateArray()).GetProperty("range")
            .GetProperty("start").GetProperty("line").GetInt32());

        JsonElement unaryHover = await RequestAtAsync(session, "textDocument/hover", uri, source, unaryUse);
        JsonElement binaryHover = await RequestAtAsync(session, "textDocument/hover", uri, source, binaryUse);
        Assert.Contains("Function<TOut, TIn>", unaryHover.GetProperty("contents").GetProperty("value").GetString());
        Assert.Contains("Function<TOut, TIn1, TIn2>", binaryHover.GetProperty("contents").GetProperty("value").GetString());

        JsonElement unaryReferences = await RequestAtAsync(session, "textDocument/references", uri, source,
            unaryUse, new { includeDeclaration = true });
        JsonElement binaryReferences = await RequestAtAsync(session, "textDocument/references", uri, source,
            binaryUse, new { includeDeclaration = true });
        Assert.Equal(2, unaryReferences.GetArrayLength());
        Assert.Equal(2, binaryReferences.GetArrayLength());

        JsonElement rename = await RequestAtAsync(session, "textDocument/rename", uri, source, unaryUse,
            newName: "UnaryFunction");
        JsonElement[] edits = rename.GetProperty("changes").GetProperty(uri).EnumerateArray().ToArray();
        Assert.Equal(2, edits.Length);
        Assert.DoesNotContain(edits, edit => edit.GetProperty("range").GetProperty("start")
            .GetProperty("line").GetInt32() == 2);

        int completionPosition = source.LastIndexOf("Fun", StringComparison.Ordinal) + "Fun".Length;
        JsonElement completion = await RequestAtAsync(session, "textDocument/completion", uri, source,
            completionPosition);
        JsonElement[] functionItems = completion.GetProperty("items").EnumerateArray()
            .Where(item => item.GetProperty("label").GetString() == "Function").ToArray();
        Assert.Equal(2, functionItems.Length);
        Assert.Contains(functionItems, item => item.GetProperty("detail").GetString()!.Contains("<TOut, TIn>"));
        Assert.Contains(functionItems, item => item.GetProperty("detail").GetString()!.Contains("<TOut, TIn1, TIn2>"));
    }

    [Fact]
    public async Task GenericTypeAliasHoverAndDefinitionUseItsConcreteTargetDeclaration()
    {
        const string source = """
            using B = Game.Box;
            namespace Game;
            struct Box<T> { public T value; }
            void Use(B<int> item) { item.value; }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("generic-alias.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = new LanguageServerSession((_, _) => Task.CompletedTask,
            diagnosticDebounce: TimeSpan.Zero);
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(new { rootUri = uri }), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        {
            textDocument = new { uri, version = 1, text = source },
        }), default);

        int aliasTarget = source.IndexOf("Box;", StringComparison.Ordinal);
        int aliasUse = source.IndexOf("B<int>", StringComparison.Ordinal);
        JsonElement targetDefinition = await RequestAtAsync(session, "textDocument/definition", uri,
            source, aliasTarget);
        JsonElement useDefinition = await RequestAtAsync(session, "textDocument/definition", uri,
            source, aliasUse);
        Assert.Equal(2, Assert.Single(targetDefinition.EnumerateArray()).GetProperty("range")
            .GetProperty("start").GetProperty("line").GetInt32());
        Assert.Equal(2, Assert.Single(useDefinition.EnumerateArray()).GetProperty("range")
            .GetProperty("start").GetProperty("line").GetInt32());

        JsonElement hover = await RequestAtAsync(session, "textDocument/hover", uri, source, aliasUse);
        Assert.Contains("Box<T>", hover.GetProperty("contents").GetProperty("value").GetString());
        Assert.Contains("Box<int>", hover.GetProperty("contents").GetProperty("value").GetString());
    }

    [Fact]
    public async Task CoreRequestsUseSemanticModelAndWorkspaceIndexes()
    {
        const string source = """
            namespace Game;
            interface IEntity {}
            struct Entity {}
            struct Player : Entity, IEntity {
                public int Health;
                public Player(int health) { Health = health; }
                public void Move(int speed) {}
            }
            Player Create() { return Player(1); }
            void Test(Player player) {
                int local = player.Health;
                player.Move(local);
            }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("main.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = new LanguageServerSession((_, _) => Task.CompletedTask,
            diagnosticDebounce: TimeSpan.Zero);
        JsonElement initialize = Result(await session.HandleRequestAsync("initialize",
            LspTestProtocol.Json(new { rootUri = uri, capabilities = new { textDocument = LspTestProtocol.HierarchicalDocumentSymbols } }), default));
        Assert.True(initialize.GetProperty("capabilities").GetProperty("hoverProvider").GetBoolean());
        string? informationalVersion = typeof(LanguageServerSession).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        Assert.False(string.IsNullOrWhiteSpace(informationalVersion));
        Assert.Equal(informationalVersion,
            initialize.GetProperty("serverInfo").GetProperty("version").GetString());
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        {
            textDocument = new { uri, version = 1, text = source },
        }), default);
        Xenon.ProjectSystem.WorkspaceSymbolIndex semanticIndex = await Assert.Single(session.Workspaces)
            .CurrentSnapshot.GetSymbolIndexAsync();
        Xenon.ProjectSystem.SymbolIndexEntry constructor = Assert.Single(semanticIndex.Entries.Where(entry =>
            entry.FunctionKind == Xenon.Compiler.Semantics.Symbols.FunctionKind.Constructor));
        Assert.Equal("Game.Player.Player", constructor.QualifiedName);

        JsonElement hover = await RequestAtAsync(session, "textDocument/hover", uri, source,
            source.LastIndexOf("Health", StringComparison.Ordinal));
        Assert.Contains("public int Health", hover.GetProperty("contents").GetProperty("value").GetString());

        JsonElement definition = await RequestAtAsync(session, "textDocument/definition", uri, source,
            source.LastIndexOf("Health", StringComparison.Ordinal));
        Assert.Equal(uri, definition[0].GetProperty("uri").GetString());

        JsonElement typeDefinition = await RequestAtAsync(session, "textDocument/typeDefinition", uri, source,
            source.IndexOf("player.Health", StringComparison.Ordinal));
        Assert.Single(typeDefinition.EnumerateArray());

        JsonElement references = await RequestAtAsync(session, "textDocument/references", uri, source,
            source.IndexOf("Health;", StringComparison.Ordinal), new { includeDeclaration = true });
        Assert.Equal(3, references.GetArrayLength());

        JsonElement implementations = await RequestAtAsync(session, "textDocument/implementation", uri, source,
            source.IndexOf("IEntity", StringComparison.Ordinal));
        Assert.Contains(implementations.EnumerateArray(), item =>
            item.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32() == 3);

        JsonElement symbols = Result(await session.HandleRequestAsync("textDocument/documentSymbol",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        JsonElement game = Assert.Single(symbols.EnumerateArray());
        Assert.Contains(game.GetProperty("children").EnumerateArray(), item =>
            item.GetProperty("name").GetString() == "Player");

        JsonElement workspaceSymbols = Result(await session.HandleRequestAsync("workspace/symbol",
            LspTestProtocol.Json(new { query = "Play" }), default));
        Assert.Contains(workspaceSymbols.EnumerateArray(), item => item.GetProperty("name").GetString() == "Player");

        int memberPosition = source.IndexOf("player.Health", StringComparison.Ordinal) + "player.".Length;
        JsonElement completion = await RequestAtAsync(session, "textDocument/completion", uri, source, memberPosition);
        Assert.Contains(completion.GetProperty("items").EnumerateArray(), item =>
            item.GetProperty("filterText").GetString() == "Health");

        int argumentPosition = source.LastIndexOf("local", StringComparison.Ordinal) + 2;
        JsonElement signature = await RequestAtAsync(session, "textDocument/signatureHelp", uri, source,
            argumentPosition);
        Assert.Contains("Move", signature.GetProperty("signatures")[0].GetProperty("label").GetString());

        JsonElement semanticTokens = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        Assert.True(semanticTokens.GetProperty("data").GetArrayLength() >= 25);

        JsonElement prepare = await RequestAtAsync(session, "textDocument/prepareRename", uri, source,
            source.LastIndexOf("local", StringComparison.Ordinal));
        Assert.Equal("local", prepare.GetProperty("placeholder").GetString());
        JsonElement rename = await RequestAtAsync(session, "textDocument/rename", uri, source,
            source.LastIndexOf("local", StringComparison.Ordinal), null, "renamed");
        Assert.Equal(2, rename.GetProperty("changes").GetProperty(uri).GetArrayLength());

        JsonElement typeRename = await RequestAtAsync(session, "textDocument/rename", uri, source,
            source.IndexOf("Player :", StringComparison.Ordinal), null, "Hero");
        string[] renamedLines = typeRename.GetProperty("changes").GetProperty(uri).EnumerateArray()
            .Select(edit => edit.GetProperty("range").GetProperty("start") is JsonElement start
                ? $"{start.GetProperty("line").GetInt32()}:{start.GetProperty("character").GetInt32()}" : "")
            .ToArray();
        Assert.Equal(new[] { "9:10", "8:25", "8:0", "5:11", "3:7" }, renamedLines);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DiagnosticsUseConfiguredLibraryTarget(bool matchingTarget)
    {
        string function = CompilationTarget.GetOperatingSystem(CompilationTarget.DefaultTriple) == 1 ? "Value" : "Other";
        if (matchingTarget) function = function == "Value" ? "Other" : "Value";
        string source = $"using Library; namespace App; int Main() {{ return {function}(); }}";
        using var directory = new TestDirectory();
        string file = directory.Write("src/main.xe", source);
        string projectPath = directory.Write("App.xeproj", """
            [project]
            name = "App"
            type = "executable"
            [source]
            root = "src"
            [libraries]
            libraries = ["Library.xelib"]
            """);
        string target = CompilationTarget.GetOperatingSystem(CompilationTarget.DefaultTriple) == 1
            ? "aarch64-apple-darwin" : "x86_64-pc-windows-msvc";
        Compilation library = Compilation.Create(
            new CompilationOptions(ConditionalCompilation: new(targetTriple: target)), [],
            SourceText.From("""
                namespace Library;
                #if XENON_WINDOWS
                public int Value() { return 1; }
                #else
                public int Other() { return 2; }
                #endif
                """, "library.xe"));
        File.WriteAllBytes(directory.PathOf("Library.xelib"),
            XelibWriter.Write(library, new XelibWriteOptions("Library")));

        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        var published = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var session = new LanguageServerSession((method, value) =>
        {
            if (method == "textDocument/publishDiagnostics")
            {
                JsonElement notification = Result(value);
                if (notification.TryGetProperty("version", out JsonElement version) && version.GetInt32() == 1)
                    published.TrySetResult(notification);
            }
            return Task.CompletedTask;
        }, diagnosticDebounce: TimeSpan.Zero);
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(new
        {
            initializationOptions = new { workspacePath = projectPath, targetTriple = matchingTarget ? target : CompilationTarget.DefaultTriple },
        }), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        {
            textDocument = new { uri, version = 1, text = source },
        }), default);

        JsonElement result = await published.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(uri, result.GetProperty("uri").GetString());
        if (matchingTarget)
        {
            Assert.Empty(result.GetProperty("diagnostics").EnumerateArray());
            Assert.Equal(target, Assert.Single(session.Workspaces).TargetTriple);
            File.AppendAllText(projectPath, "\n# trigger configuration reload\n");
            await session.HandleNotificationAsync("workspace/didChangeWatchedFiles", LspTestProtocol.Json(new
            {
                changes = new[] { new { uri = DocumentUri.FromPath(projectPath).AbsoluteUri, type = 2 } },
            }), default);
            Assert.Equal(target, Assert.Single(session.Workspaces).TargetTriple);
            Assert.False((await session.Workspaces[0].CurrentSnapshot.RootProject.GetCompilationAsync()).HasErrors);
        }
        else
        {
            Assert.Contains(result.GetProperty("diagnostics").EnumerateArray(), diagnostic =>
                diagnostic.GetProperty("code").GetString() == "XE1101");
            JsonElement definition = await RequestAtAsync(session, "textDocument/definition", uri, source,
                source.IndexOf("Main", StringComparison.Ordinal));
            Assert.Equal(JsonValueKind.Null, definition.ValueKind);
        }
    }

    [Fact]
    public async Task DiagnosticsPublishStableCompilerCodeAndCurrentVersion()
    {
        const string source = "namespace Game; void Test() { missing; }";
        using var directory = new TestDirectory();
        string file = directory.Write("main.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        var published = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var session = new LanguageServerSession((method, value) =>
        {
            if (method == "textDocument/publishDiagnostics") published.TrySetResult(Result(value));
            return Task.CompletedTask;
        }, diagnosticDebounce: TimeSpan.Zero);
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(new { rootUri = uri }), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        {
            textDocument = new { uri, version = 7, text = source },
        }), default);

        JsonElement notification = await published.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(7, notification.GetProperty("version").GetInt32());
        JsonElement diagnostic = Assert.Single(notification.GetProperty("diagnostics").EnumerateArray());
        Assert.Matches("^XE[0-9]{4}$", diagnostic.GetProperty("code").GetString());
        Assert.Equal("xenon", diagnostic.GetProperty("source").GetString());
        Assert.Equal(1, diagnostic.GetProperty("severity").GetInt32());

        JsonElement definition = await RequestAtAsync(session, "textDocument/definition", uri, source,
            source.IndexOf("missing", StringComparison.Ordinal));
        Assert.Equal(JsonValueKind.Null, definition.ValueKind);
        JsonRpcException renameError = await Assert.ThrowsAsync<JsonRpcException>(() =>
            RequestAtAsync(session, "textDocument/rename", uri, source,
                source.IndexOf("missing", StringComparison.Ordinal), null, "renamed"));
        Assert.Equal(LspErrorCodes.InvalidParams, renameError.Code);
    }

    [Fact]
    public async Task IncompleteSourceKeepsCompletionAndSignatureHelpAcrossGenerations()
    {
        const string memberSource =
            "namespace Game; struct Player { public int Health; } void Test(Player player) { player.";
        const string callSource =
            "namespace Game; void Move(int speed) {} void Test() { Move(";
        using var directory = new TestDirectory();
        string file = directory.Write("main.xe", memberSource);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = new LanguageServerSession((_, _) => Task.CompletedTask,
            diagnosticDebounce: TimeSpan.Zero);
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(new { rootUri = uri }), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        {
            textDocument = new { uri, version = 1, text = memberSource },
        }), default);

        JsonElement completion = await RequestAtAsync(session, "textDocument/completion", uri,
            memberSource, memberSource.Length);
        Assert.Contains(completion.GetProperty("items").EnumerateArray(), item =>
            item.GetProperty("filterText").GetString() == "Health");

        await session.HandleNotificationAsync("textDocument/didChange", LspTestProtocol.Json(new
        {
            textDocument = new { uri, version = 2 },
            contentChanges = new[] { new { text = callSource } },
        }), default);
        JsonElement signature = await RequestAtAsync(session, "textDocument/signatureHelp", uri,
            callSource, callSource.Length);
        Assert.Contains("Move", signature.GetProperty("signatures")[0].GetProperty("label").GetString());
    }

    [Fact]
    public async Task HoverAndDefinitionNeverLeakSymbolsAtSameOffsetFromAnotherFile()
    {
        const string targetSource = """
            namespace Target;
            struct Vector3 {}
            void Use()
            {
                Vector3 vector = Vector3();
            }
            """;
        int targetPosition = targetSource.IndexOf("Vector3 vector", StringComparison.Ordinal);
        const string foreignPrefix = "namespace Other; struct Noise { private float ";
        Assert.True(foreignPrefix.Length <= targetPosition);
        string foreignSource = foreignPrefix +
            new string(' ', targetPosition - foreignPrefix.Length) +
            "Y; public float get() { return Y; } }";
        using var directory = new TestDirectory();
        string targetFile = directory.Write("Target.xe", targetSource);
        directory.Write("Foreign.xe", foreignSource);
        string targetUri = DocumentUri.FromPath(targetFile).AbsoluteUri;
        await using var session = new LanguageServerSession((_, _) => Task.CompletedTask,
            diagnosticDebounce: TimeSpan.Zero);
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(new
        {
            rootUri = DocumentUri.FromPath(directory.Path).AbsoluteUri,
        }), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        {
            textDocument = new { uri = targetUri, version = 1, text = targetSource },
        }), default);

        foreach (int position in Enumerable.Range(targetPosition, "Vector3".Length))
        {
            JsonElement hover = await RequestAtAsync(session, "textDocument/hover", targetUri,
                targetSource, position);
            Assert.Contains("struct Vector3",
                hover.GetProperty("contents").GetProperty("value").GetString());
            JsonElement definition = await RequestAtAsync(session, "textDocument/definition",
                targetUri, targetSource, position);
            Assert.Equal(targetUri, Assert.Single(definition.EnumerateArray())
                .GetProperty("uri").GetString());
        }
    }

    [Fact]
    public async Task PropertyHoverUsesCanonicalReadonlyTypeAndMemberSyntax()
    {
        const string source = """
            namespace Example;
            struct Buffer
            {
                private byte value;
                public readonly byte* readonly Data { get { return &value; } }
            }
            void Use(Buffer buffer) { readonly byte* pointer = buffer.Data; buffer.Da }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("readonly-property.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = new LanguageServerSession((_, _) => Task.CompletedTask,
            diagnosticDebounce: TimeSpan.Zero);
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(new { rootUri = uri }), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        {
            textDocument = new { uri, version = 1, text = source },
        }), default);

        int position = source.LastIndexOf("Data", StringComparison.Ordinal);
        JsonElement hover = await RequestAtAsync(session, "textDocument/hover", uri, source, position);
        Assert.Contains("public readonly byte* readonly Data",
            hover.GetProperty("contents").GetProperty("value").GetString());
        int completionPosition = source.LastIndexOf("Da", StringComparison.Ordinal) + "Da".Length;
        JsonElement completion = await RequestAtAsync(
            session, "textDocument/completion", uri, source, completionPosition);
        JsonElement item = completion.GetProperty("items").EnumerateArray()
            .Single(candidate => candidate.GetProperty("label").GetString() == "Data");
        Assert.Contains("readonly byte* readonly Data", item.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task CharacterLiteralHoverReportsDistinctCharType()
    {
        const string source = "namespace Example; char Value() { return '😀'; }";
        using var directory = new TestDirectory();
        string file = directory.Write("char.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = new LanguageServerSession((_, _) => Task.CompletedTask,
            diagnosticDebounce: TimeSpan.Zero);
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(new { rootUri = uri }), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        {
            textDocument = new { uri, version = 1, text = source },
        }), default);

        JsonElement hover = await RequestAtAsync(session, "textDocument/hover", uri, source,
            source.IndexOf("😀", StringComparison.Ordinal));

        Assert.Contains("char", hover.GetProperty("contents").GetProperty("value").GetString());
    }

    [Fact]
    public async Task OverloadedMethodsFlowThroughCompletionSignatureHoverAndDefinition()
    {
        const string source = """
            namespace Example;
            struct Writer
            {
                public void Write(int value) {}
                public void Write(char value) {}
            }
            void Use(Writer writer)
            {
                writer.Write(1);
                writer.Write('A');
                writer.Wri;
            }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("overloads.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = new LanguageServerSession((_, _) => Task.CompletedTask,
            diagnosticDebounce: TimeSpan.Zero);
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(new { rootUri = uri }), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        {
            textDocument = new { uri, version = 1, text = source },
        }), default);

        int completionOffset = source.LastIndexOf("Wri", StringComparison.Ordinal) + 3;
        JsonElement completion = await RequestAtAsync(session, "textDocument/completion", uri, source,
            completionOffset);
        JsonElement[] writeItems = completion.GetProperty("items").EnumerateArray()
            .Where(item => item.GetProperty("label").GetString() == "Write").ToArray();
        Assert.Equal(2, writeItems.Length);
        Assert.Contains(writeItems, item => item.GetProperty("detail").GetString()!.Contains("int value"));
        Assert.Contains(writeItems, item => item.GetProperty("detail").GetString()!.Contains("char value"));

        int intCall = source.IndexOf("Write(1)", StringComparison.Ordinal);
        JsonElement signatures = await RequestAtAsync(session, "textDocument/signatureHelp", uri, source,
            intCall + "Write(".Length);
        Assert.Equal(2, signatures.GetProperty("signatures").GetArrayLength());
        int active = signatures.GetProperty("activeSignature").GetInt32();
        Assert.Contains("int value", signatures.GetProperty("signatures")[active]
            .GetProperty("label").GetString());

        JsonElement hover = await RequestAtAsync(session, "textDocument/hover", uri, source, intCall);
        Assert.Contains("Write(int value)", hover.GetProperty("contents").GetProperty("value").GetString());

        int charCall = source.IndexOf("Write('A')", StringComparison.Ordinal);
        JsonElement definition = await RequestAtAsync(session, "textDocument/definition", uri, source, charCall);
        Assert.Equal(4, Assert.Single(definition.EnumerateArray()).GetProperty("range")
            .GetProperty("start").GetProperty("line").GetInt32());
    }

    [Fact]
    public async Task OperatorExpressionsAndConversionLiteralsNavigateToDeclarations()
    {
        const string source = """
            namespace Example;
            struct Number
            {
                public static Number operator implicit(int value) { return Number(); }
                public static Number operator +(readonly Number& a, readonly Number& b) { return Number(); }
            }
            void Use() { Number a = 1; Number b = a + a; }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("operators.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = new LanguageServerSession((_, _) => Task.CompletedTask,
            diagnosticDebounce: TimeSpan.Zero);
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(new { rootUri = uri }), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        {
            textDocument = new { uri, version = 1, text = source },
        }), default);
        int operation = source.LastIndexOf('+');
        JsonElement hover = await RequestAtAsync(session, "textDocument/hover", uri, source, operation);
        Assert.Contains("operator +", hover.GetProperty("contents").GetProperty("value").GetString());
        JsonElement definition = await RequestAtAsync(session, "textDocument/definition", uri, source, operation);
        Assert.Equal(4, Assert.Single(definition.EnumerateArray()).GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
        JsonElement references = await RequestAtAsync(session, "textDocument/references", uri, source,
            operation, new { includeDeclaration = true });
        Assert.Equal(2, references.GetArrayLength());
        int literal = source.LastIndexOf("1;", StringComparison.Ordinal);
        JsonElement conversion = await RequestAtAsync(session, "textDocument/definition", uri, source, literal);
        Assert.Equal(3, Assert.Single(conversion.EnumerateArray()).GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
        await Assert.ThrowsAsync<JsonRpcException>(() =>
            RequestAtAsync(session, "textDocument/prepareRename", uri, source, operation));
    }

    [Fact]
    public async Task AsyncFunctionsExposeModifierInHoverAndCompletion()
    {
        const string source = """
            namespace Example;
            struct Result { public static void operator resolve(Result& value, int n) {} }
            async Result Value() { return 42; }
            void Use() { Result value = Value(); }
            """;
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("async.xe", source)).AbsoluteUri;
        await using var session = new LanguageServerSession((_, _) => Task.CompletedTask,
            diagnosticDebounce: TimeSpan.Zero);
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(new { rootUri = uri }), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        { textDocument = new { uri, version = 1, text = source } }), default);
        JsonElement hover = await RequestAtAsync(session, "textDocument/hover", uri, source,
            source.LastIndexOf("Value()", StringComparison.Ordinal));
        Assert.Contains("async Result", hover.GetProperty("contents").GetProperty("value").GetString());
        JsonElement completion = await RequestAtAsync(session, "textDocument/completion", uri, source,
            source.IndexOf("async", StringComparison.Ordinal));
        Assert.Contains(completion.GetProperty("items").EnumerateArray(), item => item.GetProperty("label").GetString() == "async");
    }

    [Fact]
    public async Task ReservedRuntimeNamesAreHiddenFromEditorAndCannotBeIntroducedByRename()
    {
        const string source = """
            namespace Example;
            extern void __xenon_native();
            void Visible() {}
            struct Data { public int __xenon_field; public int Value; }
            void Use() { int __xenon_local = 0; __xenon_native(); Visible(); Data data = Data(); data.Value; }
            """;
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("reserved.xe", source)).AbsoluteUri;
        await using var session = new LanguageServerSession((_, _) => Task.CompletedTask,
            diagnosticDebounce: TimeSpan.Zero);
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(new { rootUri = uri }), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        { textDocument = new { uri, version = 1, text = source } }), default);
        int call = source.LastIndexOf("__xenon_native", StringComparison.Ordinal);
        foreach (int offset in new[] { call, source.LastIndexOf("data.Value", StringComparison.Ordinal) + 5 })
        {
            JsonElement completion = await RequestAtAsync(session, "textDocument/completion", uri, source, offset);
            Assert.DoesNotContain(completion.GetProperty("items").EnumerateArray(),
                item => item.GetProperty("label").GetString()!.StartsWith("__xenon_", StringComparison.Ordinal));
        }
        JsonElement hover = await RequestAtAsync(session, "textDocument/hover", uri, source, call);
        Assert.Equal(JsonValueKind.Null, hover.ValueKind);
        JsonElement definition = await RequestAtAsync(session, "textDocument/definition", uri, source, call);
        Assert.Equal(JsonValueKind.Null, definition.ValueKind);
        JsonElement signatures = await RequestAtAsync(session, "textDocument/signatureHelp", uri, source,
            call + "__xenon_native(".Length);
        Assert.Equal(JsonValueKind.Null, signatures.ValueKind);
        JsonElement symbols = Result(await session.HandleRequestAsync("textDocument/documentSymbol",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        Assert.DoesNotContain("__xenon_", symbols.GetRawText());
        JsonElement workspace = Result(await session.HandleRequestAsync("workspace/symbol",
            LspTestProtocol.Json(new { query = "__xenon_" }), default));
        Assert.Empty(workspace.EnumerateArray());
        JsonRpcException error = await Assert.ThrowsAsync<JsonRpcException>(() => RequestAtAsync(session,
            "textDocument/rename", uri, source, source.LastIndexOf("Visible()", StringComparison.Ordinal),
            newName: "__xenon_forged"));
        Assert.Equal(LspErrorCodes.InvalidParams, error.Code);
    }

    [Theory]
    [InlineData("void F(){ if (", DiagnosticIds.UnexpectedToken)]
    [InlineData("int F(){return missing + missing;}", DiagnosticIds.UnknownIdentifier)]
    [InlineData("void F(){ int x = true; }", DiagnosticIds.TypeMismatch)]
    [InlineData("void Observe(readonly int& x) {} void F(){int x=1; readonly int& r=x; x=2; Observe(r);}", DiagnosticIds.BorrowedPlaceMutation)]
    [InlineData("void F(){ § }", DiagnosticIds.InvalidCharacter)]
    [InlineData("int F(bool v) { if(v) return 1; }", DiagnosticIds.MissingReturn)]
    [InlineData("struct S { private int V; } int F(S s) {return s.V;}", DiagnosticIds.InaccessibleSymbol)]
    [InlineData("void F<T>(int v) { int a=move v; int b=move v; }", DiagnosticIds.UseAfterMove)]
    [InlineData("struct S{} void F(int x) { var p=new(x) S(); }", DiagnosticIds.InvalidAllocatorOperand)]
    [InlineData("struct S { public int Read(){return 1;} } void Kill(S* s){delete(s);} int F(){S* s=new S(); Kill(s); return s->Read();}", DiagnosticIds.PointerUseAfterFree)]
    [InlineData("int F(){S* s=new S(); Kill(s); return s->Read();}", DiagnosticIds.PointerUseAfterFree,
        "namespace App; struct S { public int Read(){return 1;} } void Kill(S* s){delete(s);}")]
    public async Task PublishedDiagnosticsMatchCompilationAndClearAfterEdit(string body, string requiredCode,
        string? otherSource = null)
    {
        string source = "namespace App; // 🌗\r\n" + body;
        using var directory = new TestDirectory();
        string path = directory.Write("src/parity.xe", source);
        string uri = DocumentUri.FromPath(path).AbsoluteUri;
        var text = SourceText.From(source, path);
        string projectPath = directory.Write("App.xeproj", "[project]\nname=\"App\"\ntype=\"executable\"\n[source]\nroot=\"src\"");
        SourceText[] inputs = otherSource is null ? [text] :
            [text, SourceText.From(otherSource, directory.Write("src/helper.xe", otherSource))];
        var expected = Compilation.Create(inputs).Diagnostics.Where(d => d.Location.Source == text).ToArray();
        Assert.Contains(expected, diagnostic => diagnostic.Id == requiredCode);
        if (otherSource is not null) Assert.Contains(expected.SelectMany(d => d.RelatedLocations),
            related => related.Location.Source == inputs[1]);
        var versions = Enumerable.Range(0, 2).Select(_ =>
            new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        await using var session = new LanguageServerSession((method, value) =>
        {
            if (method == "textDocument/publishDiagnostics")
            {
                var notification = Result(value);
                if (notification.GetProperty("version").TryGetInt32(out int v) && v is 1 or 2)
                    versions[v - 1].TrySetResult(notification.GetProperty("diagnostics"));
            }
            return Task.CompletedTask;
        }, diagnosticDebounce: TimeSpan.Zero);
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(new
            { initializationOptions = new { workspacePath = projectPath } }), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
            { textDocument = new { uri, version = 1, text = source } }), default);
        var actual = (await versions[0].Task.WaitAsync(TimeSpan.FromSeconds(10))).EnumerateArray().ToArray();
        Assert.Equal(expected.Length, actual.Length);
        foreach (var (diagnostic, wire) in expected.Zip(actual))
        {
            Assert.Equal(diagnostic.Id, wire.GetProperty("code").GetString());
            Assert.Equal(diagnostic.Message, wire.GetProperty("message").GetString());
            Assert.Equal(diagnostic.Severity == DiagnosticSeverity.Error ? 1 : 2, wire.GetProperty("severity").GetInt32());
            Assert.Equal(Result(LspTextCoordinates.ToRange(text, diagnostic.Location.Span)).GetRawText(), wire.GetProperty("range").GetRawText());
            var related = wire.TryGetProperty("relatedInformation", out var info) && info.ValueKind == JsonValueKind.Array
                ? info.EnumerateArray().ToArray() : [];
            Assert.Equal(diagnostic.RelatedLocations.Length, related.Length);
            foreach (var (item, location) in diagnostic.RelatedLocations.Zip(related))
            {
                Assert.Equal(item.Message ?? diagnostic.Message, location.GetProperty("message").GetString());
                Assert.Equal(DocumentUri.FromPath(item.Location.Path).AbsoluteUri, location.GetProperty("location").GetProperty("uri").GetString());
                Assert.Equal(Result(LspTextCoordinates.ToRange(item.Location.Source, item.Location.Span)).GetRawText(),
                    location.GetProperty("location").GetProperty("range").GetRawText());
            }
        }
        await session.HandleNotificationAsync("textDocument/didChange", LspTestProtocol.Json(new
            { textDocument = new { uri, version = 2 }, contentChanges = new[] { new { text = "namespace App; void F() {}" } } }), default);
        Assert.Empty((await versions[1].Task.WaitAsync(TimeSpan.FromSeconds(10))).EnumerateArray());
    }

    private static async Task<JsonElement> RequestAtAsync(LanguageServerSession session, string method,
        string uri, string source, int offset, object? context = null, string? newName = null)
    {
        LspPosition position = LspTextCoordinates.ToPosition(SourceText.From(source), offset);
        object parameters = method switch
        {
            "textDocument/references" => new { textDocument = new { uri }, position, context },
            "textDocument/rename" => new { textDocument = new { uri }, position, newName },
            _ => new { textDocument = new { uri }, position },
        };
        return Result(await session.HandleRequestAsync(method, LspTestProtocol.Json(parameters), default));
    }

    private static JsonElement Result(object? value) => JsonSerializer.SerializeToElement(value,
        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
}
