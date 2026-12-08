using System.Text.Json;
using Xenon.Compiler;
using Xenon.Compiler.Libraries;
using Xenon.Compiler.Semantics;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;
using Xenon.LanguageServer.Protocol;
using Xenon.LanguageServer.Text;
using Xenon.ProjectSystem.LanguageServices;

namespace Xenon.LanguageServer.Tests;

public sealed class CoreIntelligenceHardeningTests
{
    [Fact]
    public async Task StdioClassifiesTheAwaitOperatorAndItsUseSeparately()
    {
        const string source = """
            struct Result {
                public static void operator resolve(Result& self, int value) {}
                public static void operator reject(Result& self, int error) {}
                public static bool operator await(readonly Result& self, storage<int>& value, function void() next) { value = 1; return true; }
            }
            async Result Read(Result job) { return await job; }
            """;
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        var initialized = await client.RequestAsync("initialize", new { rootUri = uri });
        var legend = initialized.GetProperty("result").GetProperty("capabilities").GetProperty("semanticTokensProvider").GetProperty("legend");
        var types = legend.GetProperty("tokenTypes").EnumerateArray().Select(t => t.GetString()).ToArray();
        var modifiers = legend.GetProperty("tokenModifiers").EnumerateArray().Select(t => t.GetString()).ToArray();
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = source } });
        var reply = await client.RequestAsync("textDocument/semanticTokens/full", new { textDocument = new { uri } });
        var tokens = DecodeTokens(source, reply.GetProperty("result").GetProperty("data")).Where(t => t.Text == "await").ToArray();
        Assert.Equal(new[] { "method", "valueKeyword" }, tokens.Select(t => types[t.Type]));
        Assert.Equal(new[] { "declaration", "definition", "static" },
            modifiers.Where((_, bit) => (tokens[0].Modifiers & (1 << bit)) != 0).Order());
        Assert.Equal(0, tokens[1].Modifiers);
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
    }

    [Fact]
    public async Task UnicodeNamespacesAndSuffixedLiteralsKeepTheirExactSemanticRanges()
    {
        const string source = "namespace Мир.𐐀; ulong Value() { return 0xFAul; }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("ranges.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        var result = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        var tokens = DecodeTokens(source, result.GetProperty("data"));
        foreach (string name in new[] { "Мир", "𐐀" })
            Assert.Contains(tokens, token => token.Text == name && LspCoreIntelligence.SemanticTokenTypes[token.Type] == "namespace");
        Assert.Contains(tokens, token => token.Text == "0xFAul" && LspCoreIntelligence.SemanticTokenTypes[token.Type] == "number");
    }

    [Fact]
    public async Task ReadonlyMemberTokensAndShiftOperatorsRespectBoundAndParsedContext()
    {
        const string source = """
            namespace App;
            readonly struct S { public int P { get { return 1; } } }
            struct Box<T> { public T field; }
            Box<Box<int>> Echo(Box<Box<int>> value) { return value; }
            int F(S s) { return s.P >> 2; }
            """;
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("generic.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        var result = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        var tokens = DecodeTokens(source, result.GetProperty("data"));
        foreach (string name in new[] { "S", "P" })
        {
            var occurrences = tokens.Where(token => token.Text == name).ToArray();
            Assert.Equal(2, occurrences.Length);
            Assert.All(occurrences, token => Assert.True((token.Modifiers & (int)ClassificationModifiers.Readonly) != 0));
        }
        Assert.DoesNotContain(tokens, token => token.Text is "<" or ">");
        var shift = Assert.Single(tokens, token => token.Text == ">>");
        Assert.Equal("operator", LspCoreIntelligence.SemanticTokenTypes[shift.Type]);
    }

    [Fact]
    public async Task SemanticTokensEncodeLiteralSpansAndWriteModifiersAfterEdits()
    {
        const string source = "namespace App;\r\nint F(int n) { /* 🌒 */ n += 42; var c = 'a'; return n; }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("tokens.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        async Task<IReadOnlyList<(string Text, int Type, int Modifiers)>> Read(string text)
        {
            var result = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
                LspTestProtocol.Json(new { textDocument = new { uri } }), default));
            return DecodeTokens(text, result.GetProperty("data"));
        }

        var tokens = await Read(source);
        int modification = 1 << Array.IndexOf(LspCoreIntelligence.SemanticTokenModifiers, "modification");
        Assert.Contains(tokens, t => t.Text == "n" && (t.Modifiers & modification) != 0);
        Assert.Contains(tokens, t => t.Text == "+=" && LspCoreIntelligence.SemanticTokenTypes[t.Type] == "operator");
        Assert.Contains(tokens, t => t.Text == "42" && LspCoreIntelligence.SemanticTokenTypes[t.Type] == "number");
        Assert.Contains(tokens, t => t.Text == "'a'" && LspCoreIntelligence.SemanticTokenTypes[t.Type] == "string");
        string edited = source.Replace("n += 42;", "var previous = n;");
        await ChangeAsync(session, uri, edited, 2);
        var updated = await Read(edited);
        Assert.DoesNotContain(updated, t => t.Text == "42" || (t.Modifiers & modification) != 0);
    }

    [Fact]
    public async Task HoverAdaptsTheSnapshotOccurrenceAfterANonBmpCharacter()
    {
        const string source = "namespace App;\r\n/* 🌒 */ int Echo(int n) { return n; }\r\nint Use() { return Echo(1); }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("hover.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        var snapshot = Assert.Single(session.Workspaces).CurrentSnapshot;
        var document = Assert.Single(snapshot.Documents);
        var services = new DocumentLanguageServices(snapshot, document.Id);
        int offset = source.IndexOf("Echo", StringComparison.Ordinal);
        var occurrence = Assert.IsType<HoverInfo>(await services.GetHoverAsync(offset));
        Assert.Equal(new TextSpan(offset, 4), occurrence.Span);
        var reply = await RequestAtAsync(session, "textDocument/hover", uri, source, offset);
        Assert.Contains(occurrence.Display, reply.GetProperty("contents").GetProperty("value").GetString());
        var start = reply.GetProperty("range").GetProperty("start");
        Assert.Equal(1, start.GetProperty("line").GetInt32());
        Assert.Equal("/* 🌒 */ int ".Length, start.GetProperty("character").GetInt32());
    }

    [Fact]
    public async Task DotAfterAnInferredPointerOffersImportedExtensions()
    {
        const string source = """
            using Core;
            using Extensions;
            namespace Program;
            int Main() {
                var str = new String("Hello world");
                str.
                return 0;
            }
            """;
        using var directory = new TestDirectory();
        string project = directory.Write("App.xeproj", Project("App"));
        directory.Write("src/String.xe", """
            namespace Core;
            public struct String {
                public readonly byte* Str;
                public String(readonly byte* chars) { Str = chars; }
            }
            """);
        directory.Write("src/Extensions.xe", """
            using Core;
            namespace Extensions;
            extern void puts(readonly byte* str);
            public void Log(this String* source) { puts(source->Str); }
            public void Trace<T>(this T* source, int level) {}
            public void IntOnly(this int value) {}
            public void Plain(String* value) {}
            private void Hidden(this String* value) {}
            """);
        string uri = DocumentUri.FromPath(directory.Write("src/main.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, project, source);
        async Task<JsonElement> Complete(string text, string marker, string trigger) =>
            Result(await session.HandleRequestAsync("textDocument/completion", LspTestProtocol.Json(new {
                textDocument = new { uri },
                position = LspTextCoordinates.ToPosition(SourceText.From(text), text.IndexOf(marker, StringComparison.Ordinal) + marker.Length),
                context = new { triggerKind = 2, triggerCharacter = trigger }
            }), default));

        var completion = await Complete(source, "str.", ".");
        AssertCompletionItem(completion, "Log", LspCompletionItemKindAdapter.ToCompletionItemKind(EditorSymbolKind.Method), "method");
        Assert.Contains("Trace", Labels(completion));
        Assert.DoesNotContain(Labels(completion), name => name is "IntOnly" or "Plain" or "Hidden" or "Str");

        string arrow = source.Replace("str.", "str->");
        await ChangeAsync(session, uri, arrow, 2);
        var fields = Labels(await Complete(arrow, "str->", ">"));
        Assert.Contains("Str", fields);
        Assert.DoesNotContain("Log", fields);

        string withoutImport = source.Replace("using Extensions;", "");
        await ChangeAsync(session, uri, withoutImport, 3);
        Assert.DoesNotContain("Log", Labels(await Complete(withoutImport, "str.", ".")));
    }

    [Fact]
    public async Task ExtensionNamesAndReceiverModifiersHaveSemanticTokens()
    {
        const string source = """
            namespace Example;
            int Twice(this int n) { return n + n; }
            T Echo<T>(this T x) { return move x; }
            struct Counter { public int n; public int Read() { return this.n; } }
            int Run(int n) { return n.Echo().Twice() + n.Echo<int>() + Example.Echo(n) + Twice(n); }
            """;
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("extensions.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        var response = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        var tokens = DecodeTokens(source, response.GetProperty("data"));
        string[] Types(string name) => tokens.Where(token => token.Text == name)
            .Select(token => LspCoreIntelligence.SemanticTokenTypes[token.Type]).ToArray();
        Assert.Equal(new[] { "function", "method", "method", "function" }, Types("Echo"));
        Assert.Equal(new[] { "function", "method", "function" }, Types("Twice"));
        Assert.Equal(new[] { "modifier", "modifier", "expressionKeyword" }, Types("this"));
    }

    [Fact]
    public async Task ImportedExtensionIsHighlightedOnlyWhereItResolves()
    {
        const string source = """
            using Lib;
            namespace App;
            int Run(int n) { return n.Read() + Lib.Read<int>(n); }
            """;
        using var directory = new TestDirectory();
        var library = Compilation.Create(SourceText.From("namespace Lib; public int Read<T>(this T x) { return 1; }"));
        File.WriteAllBytes(directory.PathOf("Lib.xelib"), XelibWriter.Write(library, new XelibWriteOptions("Lib")));
        string project = directory.Write("App.xeproj", Project("App") + "\n[libraries]\nlibraries = [\"Lib.xelib\"]");
        string uri = DocumentUri.FromPath(directory.Write("src/main.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, project, source);

        async Task<string[]> ReadTokens(string text)
        {
            var response = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
                LspTestProtocol.Json(new { textDocument = new { uri } }), default));
            return DecodeTokens(text, response.GetProperty("data")).Where(token => token.Text == "Read")
                .Select(token => LspCoreIntelligence.SemanticTokenTypes[token.Type]).ToArray();
        }

        Assert.Equal(new[] { "method", "function" }, await ReadTokens(source));
        string withoutImport = source.Replace("using Lib;", "");
        await ChangeAsync(session, uri, withoutImport, 2);
        Assert.Equal(new[] { "function" }, await ReadTokens(withoutImport));
    }

    [Theory]
    [InlineData("Doom.Core")]
    [InlineData("Doom.Core.Images")]
    public async Task EveryQualifiedNamespacePartHasNamespaceTokens(string name)
    {
        string source = $"namespace {name}; struct Item {{}}";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("namespace.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        JsonElement result = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        var tokens = DecodeTokens(source, result.GetProperty("data"));
        foreach (string part in name.Split('.'))
        {
            var token = Assert.Single(tokens, token => token.Text == part);
            Assert.Equal(0, token.Type);
            Assert.Equal(1, token.Modifiers & 1);
        }
        Assert.Equal(1, Assert.Single(tokens, token => token.Text == "Item").Type);
    }

    [Theory]
    [InlineData("var count = 10u;", "count = 20u;", "uint count")]
    [InlineData("readonly var count = 10u;", "count;", "uint count")]
    [InlineData("var count = Item();", "count;", "Item count")]
    [InlineData("readonly var count = Item();", "count;", "Item count")]
    public async Task InferredLocalExposesItsTypeAndDeclarationKeywordToTheEditor(
        string declaration, string use, string expectedHover)
    {
        string source = $"namespace App; struct Item {{}} void Test() {{ {declaration} {use} }}";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("inference.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);

        JsonElement hover = await RequestAtAsync(session, "textDocument/hover", uri, source,
            source.LastIndexOf("count", StringComparison.Ordinal));
        Assert.Contains(expectedHover, hover.GetProperty("contents").GetProperty("value").GetString());

        JsonElement tokens = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        var inferredKeyword = Assert.Single(DecodeTokens(source, tokens.GetProperty("data")), token => token.Text == "var");
        Assert.Equal(20, inferredKeyword.Type);
    }

    [Fact]
    public async Task ImportedXelibNestedReadonlyValueKeepsMembersVisibleForCompletion()
    {
        const string source = """
            using Xenon.IO;
            namespace App;
            void Main(Text& text)
            {
                Console.Out.WriteLine(text);
            }
            void Complete()
            {
                Console.Out.
            }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("src/main.xe", source);
        string project = directory.Write("App.xeproj", """
            [project]
            name = "App"
            type = "executable"
            [source]
            root = "src"
            [libraries]
            libraries = ["Console.xelib"]
            """);
        Compilation library = Compilation.Create(SourceText.From("""
            namespace Xenon.IO;
            struct Text {}
            struct ConsoleWriter
            {
                public void readonly WriteLine(Text& text) {}
            }
            struct Console
            {
                public static readonly ConsoleWriter Out;
            }
            """, "console.xe"));
        Assert.False(library.HasErrors, string.Join(Environment.NewLine,
            library.Diagnostics.Select(diagnostic => diagnostic.Message)));
        File.WriteAllBytes(directory.PathOf("Console.xelib"),
            XelibWriter.Write(library, new XelibWriteOptions("Console")));

        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, project, source);
        JsonElement response = Result(await session.HandleRequestAsync(
            "textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        var tokens = DecodeTokens(source, response.GetProperty("data"));

        Assert.Contains(tokens, token => token.Text == "Console" && token.Type == 1);
        Assert.Contains(tokens, token => token.Text == "Out" && token.Type == 9);
        JsonElement completion = await RequestAtAsync(session, "textDocument/completion", uri, source,
            source.IndexOf("Console.Out.", StringComparison.Ordinal) + "Console.Out.".Length);
        Assert.Contains("WriteLine", Labels(completion));
        Compilation app = await Assert.Single(session.Workspaces).CurrentSnapshot.RootProject
            .GetCompilationAsync();
        Assert.DoesNotContain(app.Diagnostics, diagnostic =>
            diagnostic.Message.Contains("mutable method 'WriteLine'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SemanticRequestDetectsRebuiltXelibWithoutAFileWatchEvent()
    {
        const string source = """
            using Xenon.IO;
            namespace App;
            void Main(Text& text)
            {
                Console.Out.WriteLine(text);
            }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("src/main.xe", source);
        string project = directory.Write("App.xeproj", """
            [project]
            name = "App"
            type = "executable"
            [source]
            root = "src"
            [libraries]
            libraries = ["Console.xelib"]
            """);
        string libraryPath = directory.PathOf("Console.xelib");
        WriteLibrary(isReadonly: false, "Initial mutable version.");

        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        int reloadAttempts = 0;
        var hooks = new LanguageServerRuntimeHooks
        {
            BeforeReloadCommitAsync = _ => ++reloadAttempts switch
            {
                1 => Task.FromException(new IOException("simulated transient reload failure")),
                2 => ReplaceWhileReloading(),
                _ => Task.CompletedTask,
            },
        };
        await using var session = await CreateSessionAsync(uri, project, source, hooks);
        Compilation before = await Assert.Single(session.Workspaces).CurrentSnapshot.RootProject
            .GetCompilationAsync();
        Assert.Contains(before.Diagnostics, diagnostic =>
            diagnostic.Message.Contains("mutable method 'WriteLine'", StringComparison.Ordinal));

        WriteLibrary(isReadonly: true, "Intermediate readonly version.");
        int writeLine = source.IndexOf("WriteLine", StringComparison.Ordinal);
        _ = await RequestAtAsync(session, "textDocument/hover", uri, source, writeLine);
        Compilation afterRejectedReload = await Assert.Single(session.Workspaces).CurrentSnapshot.RootProject
            .GetCompilationAsync();
        Assert.Contains(afterRejectedReload.Diagnostics, diagnostic =>
            diagnostic.Message.Contains("mutable method 'WriteLine'", StringComparison.Ordinal));

        await Task.Delay(TimeSpan.FromMilliseconds(300));
        JsonElement intermediate = await RequestAtAsync(session, "textDocument/hover", uri, source, writeLine);
        Assert.Contains("Latest readonly version.",
            intermediate.GetProperty("contents").GetProperty("value").GetString());

        JsonElement latest = await RequestAtAsync(session, "textDocument/hover", uri, source, writeLine);
        string latestHover = latest.GetProperty("contents").GetProperty("value").GetString()!;
        Assert.Contains("readonly WriteLine", latestHover);
        Assert.Contains("Latest readonly version.", latestHover);
        Assert.Equal(3, reloadAttempts);

        Compilation after = await Assert.Single(session.Workspaces).CurrentSnapshot.RootProject
            .GetCompilationAsync();
        Assert.DoesNotContain(after.Diagnostics, diagnostic =>
            diagnostic.Message.Contains("mutable method 'WriteLine'", StringComparison.Ordinal));

        Task ReplaceWhileReloading()
        {
            WriteLibrary(isReadonly: true, "Latest readonly version.");
            return Task.CompletedTask;
        }

        void WriteLibrary(bool isReadonly, string documentation)
        {
            string modifier = isReadonly ? "readonly " : string.Empty;
            Compilation library = Compilation.Create(SourceText.From($$"""
                namespace Xenon.IO;
                struct Text {}
                struct ConsoleWriter
                {
                    /// <summary>{{documentation}}</summary>
                    public void {{modifier}}WriteLine(Text& text) {}
                }
                struct Console
                {
                    public static readonly ConsoleWriter Out;
                }
                """, "console.xe"));
            Assert.False(library.HasErrors, string.Join(Environment.NewLine, library.Diagnostics));
            File.WriteAllBytes(libraryPath,
                XelibWriter.Write(library, new XelibWriteOptions("Console")));
        }
    }

    [Fact]
    public async Task ImportedXelibConstructorReceivesTheTypeSemanticToken()
    {
        const string source = """
            using Xenon.String;
            namespace App;
            int Main()
            {
                String value = String("Hello world!");
                return 0;
            }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("src/main.xe", source);
        string project = directory.Write("App.xeproj", """
            [project]
            name = "App"
            type = "executable"
            [source]
            root = "src"
            [libraries]
            libraries = ["String.xelib"]
            """);
        Compilation library = Compilation.Create(SourceText.From("""
            namespace Xenon.String;
            struct String
            {
                public String(readonly byte* value) {}
            }
            """, "string.xe"));
        Assert.False(library.HasErrors, string.Join(Environment.NewLine,
            library.Diagnostics.Select(diagnostic => diagnostic.Message)));
        File.WriteAllBytes(directory.PathOf("String.xelib"),
            XelibWriter.Write(library, new XelibWriteOptions("String")));

        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, project, source);
        JsonElement response = Result(await session.HandleRequestAsync(
            "textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        var strings = DecodeTokens(source, response.GetProperty("data"))
            .Where(token => token.Text == "String").ToArray();

        // The import names the namespace. The annotation and constructor name the type.
        Assert.Equal(new[] { 0, 1, 1 }, strings.Select(token => token.Type));
    }

    [Fact]
    public async Task IndexerRenameIsRejectedWhilePropertyAndMethodRemainRenameable()
    {
        const string source = """
            namespace App;
            struct Box {
                public int Value { get { return 1; } set {} }
                public int this[int index] { get { return index; } }
                public void Run() {}
            }
            void Test(Box box) { int a = box[0]; int b = box.Value; box.Run(); }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("main.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        foreach (int position in new[]
        {
            source.IndexOf("this[", StringComparison.Ordinal),
            source.IndexOf("[0]", StringComparison.Ordinal),
            source.IndexOf("get {", StringComparison.Ordinal),
            source.IndexOf("set {}", StringComparison.Ordinal),
        })
        {
            await Assert.ThrowsAsync<JsonRpcException>(() => RequestAtAsync(session,
                "textDocument/prepareRename", uri, source, position));
            await Assert.ThrowsAsync<JsonRpcException>(() => RequestAtAsync(session,
                "textDocument/rename", uri, source, position, newName: "Item"));
        }

        JsonElement property = await RequestAtAsync(session, "textDocument/rename", uri, source,
            source.IndexOf("Value {", StringComparison.Ordinal), newName: "Current");
        Assert.Equal(2, property.GetProperty("changes").GetProperty(uri).GetArrayLength());
        JsonElement method = await RequestAtAsync(session, "textDocument/rename", uri, source,
            source.IndexOf("Run()", StringComparison.Ordinal), newName: "Execute");
        Assert.Equal(2, method.GetProperty("changes").GetProperty(uri).GetArrayLength());
    }

    [Fact]
    public async Task RenameUpdatesCompleteOverrideAndInterfaceFamilyOnly()
    {
        const string source = """
            namespace App;
            interface IUpdatable { void Update(); }
            struct Base { public virtual void Update() {} }
            struct Child : Base, IUpdatable { public override void Update() {} }
            struct GrandChild : Child { public override void Update() {} }
            struct Second : IUpdatable { public void Update() {} }
            struct Other { public void Update() {} }
            void Test(Base& a, Child& b, GrandChild& c, IUpdatable& d, Second& e, Other& other) {
                a.Update(); b.Update(); c.Update(); d.Update(); e.Update(); other.Update();
            }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("main.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        JsonElement rename = await RequestAtAsync(session, "textDocument/rename", uri, source,
            source.IndexOf("override void Update", StringComparison.Ordinal) + "override void ".Length,
            newName: "Tick");
        string changed = ApplyEdits(source, rename.GetProperty("changes").GetProperty(uri));

        Assert.Contains("interface IUpdatable { void Tick(); }", changed);
        Assert.Contains("public virtual void Tick()", changed);
        Assert.Contains("public override void Tick()", changed);
        Assert.Contains("struct Second : IUpdatable { public void Tick()", changed);
        Assert.Contains("a.Tick(); b.Tick(); c.Tick(); d.Tick(); e.Tick();", changed);
        Assert.Contains("struct Other { public void Update()", changed);
        Assert.Contains("other.Update();", changed);

        const string collision = """
            namespace App;
            interface IUpdatable { void Update(); }
            struct Base { public virtual void Update() {} }
            struct Child : Base, IUpdatable { public override void Update() {} public void Tick() {} }
            """;
        await ChangeAsync(session, uri, collision, 2);
        await Assert.ThrowsAsync<JsonRpcException>(() => RequestAtAsync(session, "textDocument/rename",
            uri, collision, collision.IndexOf("virtual void Update", StringComparison.Ordinal) +
                "virtual void ".Length, newName: "Tick"));
    }

    [Fact]
    public async Task ReferencesFromTransitiveConsumersFollowAnUnsavedSignatureChange()
    {
        using var directory = new TestDirectory();
        const string core = "namespace Core; public int Value() { return 1; }";
        const string app = "using Core; namespace App; long Use() { return Value(); }";
        directory.Write("Core/Core.xeproj", Project("Core"));
        string coreUri = DocumentUri.FromPath(directory.Write("Core/src/core.xe", core)).AbsoluteUri;
        directory.Write("Middle/Middle.xeproj", Project("Middle") + "\n[references]\nprojects = [\"../Core/Core.xeproj\"]");
        directory.Write("Middle/src/middle.xe", "namespace Middle; public struct Marker {}");
        string root = directory.Write("App/App.xeproj", Project("App") + "\n[references]\nprojects = [\"../Middle/Middle.xeproj\"]");
        string appUri = DocumentUri.FromPath(directory.Write("App/src/app.xe", app)).AbsoluteUri;
        await using var session = await CreateSessionAsync(coreUri, root, core);
        await AssertReference(core);
        string updated = core.Replace("int Value", "long Value", StringComparison.Ordinal);
        await ChangeAsync(session, coreUri, updated, 2);
        await AssertReference(updated);

        async Task AssertReference(string current)
        {
            JsonElement locations = await RequestAtAsync(session, "textDocument/references", coreUri, current,
                current.IndexOf("Value", StringComparison.Ordinal), new { includeDeclaration = false });
            JsonElement occurrence = Assert.Single(locations.EnumerateArray());
            Assert.Equal(appUri, occurrence.GetProperty("uri").GetString());
            Assert.Equal(app.IndexOf("Value", StringComparison.Ordinal),
                occurrence.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
        }
    }

    [Fact]
    public async Task CrossProjectMemberFamilyRenameIsAtomic()
    {
        using var directory = new TestDirectory();
        string coreManifest = directory.Write("Core/Core.xeproj", Project("Core"));
        const string core = """
            namespace Core;
            interface IUpdatable { void Update(); }
            struct Base : IUpdatable { public virtual void Update() {} }
            """;
        string coreFile = directory.Write("Core/src/core.xe", core);
        string gameManifest = directory.Write("Game/Game.xeproj", """
            [project]
            name = "Game"
            type = "executable"
            [source]
            root = "src"
            [references]
            projects = ["../Core/Core.xeproj"]
            """);
        const string game = """
            using Core;
            namespace Game;
            struct Player : Base { public override void Update() {} }
            void Test(Player& player) { player.Update(); }
            """;
        string gameFile = directory.Write("Game/src/main.xe", game);
        string gameUri = DocumentUri.FromPath(gameFile).AbsoluteUri;
        string coreUri = DocumentUri.FromPath(coreFile).AbsoluteUri;
        await using var session = await CreateSessionAsync(gameUri, gameManifest, game);

        JsonElement rename = await RequestAtAsync(session, "textDocument/rename", gameUri, game,
            game.IndexOf("Update()", StringComparison.Ordinal), newName: "Tick");
        JsonElement changes = rename.GetProperty("changes");
        Assert.True(changes.TryGetProperty(coreUri, out JsonElement coreEdits));
        Assert.True(changes.TryGetProperty(gameUri, out JsonElement gameEdits));
        Assert.Equal(2, coreEdits.GetArrayLength());
        Assert.Equal(2, gameEdits.GetArrayLength());
        _ = coreManifest;
    }

    [Fact]
    public async Task SharedPhysicalReferencesAreDeduplicatedAndSharedDeclarationsAreRejected()
    {
        using var directory = new TestDirectory();
        directory.Write("Core/Core.xeproj", Project("Core"));
        const string core = "namespace Core; public void Target() {}";
        string coreFile = directory.Write("Core/src/core.xe", core);
        const string shared = "namespace Shared; void Use() { Core.Target(); }";
        string sharedFile = directory.Write("Shared/shared.xe", shared);
        foreach (string project in new[] { "B", "C" })
            directory.Write($"{project}/{project}.xeproj", $"""
                [project]
                name = "{project}"
                type = "static-library"
                [source]
                root = "../Shared"
                [references]
                projects = ["../Core/Core.xeproj"]
                """);
        string manifest = directory.Write("Both.xws", """
            [workspace]
            projects = ["Core/Core.xeproj", "B/B.xeproj", "C/C.xeproj"]
            """);
        string coreUri = DocumentUri.FromPath(coreFile).AbsoluteUri;
        string sharedUri = DocumentUri.FromPath(sharedFile).AbsoluteUri;
        await using var session = await CreateSessionAsync(coreUri, manifest, core);

        JsonElement rename = await RequestAtAsync(session, "textDocument/rename", coreUri, core,
            core.IndexOf("Target", StringComparison.Ordinal), newName: "Renamed");
        Assert.Single(rename.GetProperty("changes").GetProperty(sharedUri).EnumerateArray());

        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        {
            textDocument = new { uri = sharedUri, version = 1, text = shared },
        }), default);
        await Assert.ThrowsAsync<JsonRpcException>(() => RequestAtAsync(session, "textDocument/rename",
            sharedUri, shared, shared.IndexOf("Use", StringComparison.Ordinal), newName: "Execute"));
    }

    [Fact]
    public async Task RootCompletionAndEditorClassificationsAreConsistentAndHideAccessors()
    {
        using var directory = new TestDirectory();
        directory.Write("Library/Library.xeproj", Project("Library"));
        directory.Write("Library/src/library.xe", "namespace Library.Tools; struct Remote {}");
        directory.Write("Hidden/Hidden.xeproj", Project("Hidden"));
        directory.Write("Hidden/src/hidden.xe", "namespace Hidden.Secret; struct Invisible {}");
        string manifest = directory.Write("App/App.xeproj", """
            [project]
            name = "App"
            type = "executable"
            [source]
            root = "src"
            [references]
            projects = ["../Library/Library.xeproj"]
            """);
        const string source = """
            namespace App;
            template Equatable { void Equal(); }
            enum State { Ready }
            interface IService { int Value { get; set; } }
            const int Global = 1;
            int Free() { return Global; }
            struct Library {
                public int Field;
                const int Limit = 1;
                public int Value { get { return Field; } set { Field = value; } }
                public int this[int index] { get { return index; } }
                public Library() {}
                public void Run() {}
            }
            void Test<T>(Library box, T value) where T : Equatable { int local = 0; box.; State.; }
            """;
        string file = directory.Write("App/src/main.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, manifest, source);

        int generalPosition = source.IndexOf("box.;", StringComparison.Ordinal) - 1;
        JsonElement general = await RequestAtAsync(session, "textDocument/completion", uri, source,
            generalPosition);
        JsonElement[] libraries = general.GetProperty("items").EnumerateArray().Where(item =>
            item.GetProperty("filterText").GetString() == "Library").ToArray();
        Assert.Contains(libraries, item => item.GetProperty("kind").GetInt32() == 9);  // Module
        Assert.Contains(libraries, item => item.GetProperty("kind").GetInt32() == 22); // Struct
        Assert.DoesNotContain(general.GetProperty("items").EnumerateArray(), item =>
            item.GetProperty("filterText").GetString() == "Hidden");

        JsonElement members = await RequestAtAsync(session, "textDocument/completion", uri, source,
            source.IndexOf("box.;", StringComparison.Ordinal) + "box.".Length);
        Assert.Contains(members.GetProperty("items").EnumerateArray(), item =>
            item.GetProperty("filterText").GetString() == "Run" && item.GetProperty("kind").GetInt32() == 3);
        Assert.Contains(members.GetProperty("items").EnumerateArray(), item =>
            item.GetProperty("filterText").GetString() == "Value" && item.GetProperty("kind").GetInt32() == 10);
        JsonElement enumMembers = await RequestAtAsync(session, "textDocument/completion", uri, source,
            source.IndexOf("State.;", StringComparison.Ordinal) + "State.".Length);
        Assert.Contains(enumMembers.GetProperty("items").EnumerateArray(), item =>
            item.GetProperty("filterText").GetString() == "Ready" && item.GetProperty("kind").GetInt32() == 20);

        AssertCompletionItem(general, "Library", 9, "namespace");
        AssertCompletionItem(general, "Library", 22, "struct");
        AssertCompletionItem(general, "IService", 8, "interface");
        AssertCompletionItem(general, "Equatable", 18, "template");
        AssertCompletionItem(general, "State", 13, "enum");
        AssertCompletionItem(general, "Global", 21, "constant");
        AssertCompletionItem(general, "Free", 3, "function");
        AssertCompletionItem(general, "box", 12, "parameter");
        AssertCompletionItem(general, "local", 6, "local");
        AssertCompletionItem(general, "T", 25, "type parameter");
        AssertCompletionItem(members, "Field", 5, "field");
        AssertCompletionItem(members, "Value", 10, "property");
        AssertCompletionItem(members, "this", 23, "indexer");
        AssertCompletionItem(members, "Run", 3, "method");
        AssertCompletionItem(enumMembers, "Ready", 20, "enum member");

        JsonElement outline = Result(await session.HandleRequestAsync("textDocument/documentSymbol",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        JsonElement[] flat = FlattenSymbols(outline).ToArray();
        Assert.Contains(flat, item => HasKind(item, "Ready", 22));
        Assert.Contains(flat, item => HasKind(item, "Library", 23));
        Assert.Contains(flat, item => HasKind(item, "IService", 11));
        Assert.Contains(flat, item => HasKind(item, "Global", 14));
        Assert.Contains(flat, item => HasKind(item, "Free", 12));
        Assert.Contains(flat, item => HasKind(item, "this", 7));
        Assert.Contains(flat, item => HasKind(item, "Library", 9));
        Assert.Contains(flat, item => HasKind(item, "Run", 6));
        Assert.DoesNotContain(flat, item => item.GetProperty("name").GetString() is "get_Value" or "set_Value");

        JsonElement tokenResponse = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        var tokens = DecodeTokens(source, tokenResponse.GetProperty("data"));
        Assert.Contains(tokens, token => token.Text == "Value");
        Assert.Contains(tokens, token => token.Text == "this");
        Assert.Contains(tokens, token => token.Text == "Run");
        Assert.All(tokens.Where(token => token.Text is "get" or "set"),
            token => Assert.Equal(21, token.Type));
    }

    [Fact]
    public async Task DoWhileKeywordsReceiveControlFlowTokens()
    {
        const string source = "namespace App; void Run() { do {} while (false); }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        JsonElement response = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        var tokens = DecodeTokens(source, response.GetProperty("data"));
        Assert.Equal(19, tokens.Single(token => token.Text == "do").Type);
        Assert.Equal(19, tokens.Single(token => token.Text == "while").Type);
    }

    [Fact]
    public async Task CompletionUsesReferencedProjectNamespacesAndContextualCompilerKeywords()
    {
        using var directory = new TestDirectory();
        directory.Write("Library/Library.xeproj", """
            [project]
            name = "Library"
            type = "static-library"
            [source]
            root = "src"
            """);
        directory.Write("Library/src/library.xe", """
            namespace Library.Tools;
            struct Item {}
            public int Run() { return 1; }
            """);
        string manifest = directory.Write("App/App.xeproj", """
            [project]
            name = "App"
            type = "executable"
            [source]
            root = "src"
            [references]
            projects = ["../Library/Library.xeproj"]
            """);
        const string source = "namespace App; void Test() { Library.Tools. }";
        string file = directory.Write("App/src/main.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, manifest, source);

        JsonElement memberCompletion = await RequestAtAsync(session, "textDocument/completion", uri,
            source, source.IndexOf("Library.Tools.", StringComparison.Ordinal) + "Library.Tools.".Length);
        string[] memberLabels = Labels(memberCompletion);
        Assert.Contains("Item", memberLabels);
        Assert.Contains("Run", memberLabels);

        const string keywordSource = "namespace App; void Test() {  }";
        await ChangeAsync(session, uri, keywordSource, 2);
        JsonElement keywordCompletion = await RequestAtAsync(session, "textDocument/completion", uri,
            keywordSource, keywordSource.IndexOf("  }", StringComparison.Ordinal) + 1);
        string[] labels = Labels(keywordCompletion);
        Assert.Contains("return", labels);
        foreach (string invalid in new[] { "namespace", "public", "await", "resolve", "reject" })
            Assert.DoesNotContain(invalid, labels);
        JsonElement[] keywordItems = keywordCompletion.GetProperty("items").EnumerateArray().ToArray();
        AssertKeywordDetails(keywordItems, ["unique", "shared", "weak", "storage", "pin", "atomic", "function"],
            "type-forming keyword");
        AssertKeywordDetails(keywordItems, ["new", "move", "lock"], "value-forming keyword");
        AssertKeywordDetails(keywordItems, ["malloc", "calloc", "free", "delete", "destruct"], "lifetime operation keyword");
        AssertKeywordDetails(keywordItems, ["true", "false", "null"], "literal keyword");
        AssertKeywordDetails(keywordItems, ["var"], "local variable type inference");
        AssertKeywordDetails(keywordItems,
            ["void", "bool", "byte", "char", "sbyte", "short", "ushort", "int", "uint", "long", "ulong",
                "float", "double", "nint", "nuint", "clong", "culong"],
            "primitive type", 22);

        const string asyncSource = "namespace App; async Result Run() { return job; }";
        await ChangeAsync(session, uri, asyncSource, 3);
        var asyncItems = await RequestAtAsync(session, "textDocument/completion", uri, asyncSource,
            asyncSource.IndexOf("job", StringComparison.Ordinal));
        AssertKeywordDetails(asyncItems.GetProperty("items").EnumerateArray().ToArray(), ["await"], "value-forming keyword");

        const string operatorSource = "namespace App; struct Result { public static void operator resolve(Result& self, int value) {} }";
        await ChangeAsync(session, uri, operatorSource, 4);
        var operatorItems = await RequestAtAsync(session, "textDocument/completion", uri, operatorSource,
            operatorSource.IndexOf("resolve", StringComparison.Ordinal));
        AssertKeywordDetails(operatorItems.GetProperty("items").EnumerateArray().ToArray(), ["resolve", "reject"], "completion operator");
    }

    private static void AssertKeywordDetails(JsonElement[] items, string[] keywords, string detail, int kind = 14)
    {
        foreach (string keyword in keywords)
        {
            JsonElement item = Assert.Single(items.Where(candidate =>
                candidate.GetProperty("label").GetString() == keyword));
            Assert.Equal(kind, item.GetProperty("kind").GetInt32());
            Assert.Equal(detail, item.GetProperty("detail").GetString());
        }
    }

    [Fact]
    public async Task RenameUsesExactOwnershipAndRejectsRealScopeCollisions()
    {
        using var directory = new TestDirectory();
        directory.Write("A/A.xeproj", Project("A"));
        directory.Write("B/B.xeproj", Project("B"));
        const string sourceA = """
            namespace Game;
            struct Player { public Player() {} ~Player() {} }
            Player Make() { return Player(); }
            """;
        const string sourceB = """
            namespace Game;
            struct Player { public Player() {} ~Player() {} }
            Player Make() { return Player(); }
            """;
        string fileA = directory.Write("A/src/main.xe", sourceA);
        string fileB = directory.Write("B/src/main.xe", sourceB);
        string manifest = directory.Write("Both.xws", """
            [workspace]
            projects = ["A/A.xeproj", "B/B.xeproj"]
            """);
        string uriA = DocumentUri.FromPath(fileA).AbsoluteUri;
        string uriB = DocumentUri.FromPath(fileB).AbsoluteUri;
        await using var session = await CreateSessionAsync(uriA, manifest, sourceA);

        JsonElement rename = await RequestAtAsync(session, "textDocument/rename", uriA, sourceA,
            sourceA.IndexOf("Player {", StringComparison.Ordinal), newName: "Hero");
        JsonElement changes = rename.GetProperty("changes");
        Assert.True(changes.TryGetProperty(uriA, out JsonElement edits));
        Assert.Equal(5, edits.GetArrayLength());
        Assert.False(changes.TryGetProperty(uriB, out _));

        const string collisions = """
            namespace Game;
            struct Box { int first; int second; }
            void Test(int parameter)
            {
                int value = 1;
                int later = value;
                { int nested = value; }
            }
            """;
        await ChangeAsync(session, uriA, collisions, 2);
        await Assert.ThrowsAsync<JsonRpcException>(() => RequestAtAsync(session, "textDocument/rename",
            uriA, collisions, collisions.IndexOf("value =", StringComparison.Ordinal), newName: "later"));
        await Assert.ThrowsAsync<JsonRpcException>(() => RequestAtAsync(session, "textDocument/rename",
            uriA, collisions, collisions.IndexOf("parameter", StringComparison.Ordinal), newName: "value"));
        await Assert.ThrowsAsync<JsonRpcException>(() => RequestAtAsync(session, "textDocument/rename",
            uriA, collisions, collisions.IndexOf("first", StringComparison.Ordinal), newName: "second"));
        JsonElement nestedRename = await RequestAtAsync(session, "textDocument/rename", uriA, collisions,
            collisions.IndexOf("nested", StringComparison.Ordinal), newName: "later");
        Assert.Single(nestedRename.GetProperty("changes").GetProperty(uriA).EnumerateArray());
    }

    [Fact]
    public async Task ConstructionReferencesAndTypeDefinitionResolveToNominalType()
    {
        const string source = """
            namespace Game;
            struct Player { public Player() {} }
            void Test(Player value, Player* pointer)
            {
                Player local = Player();
                Player* heap = new Player();
            }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("main.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        int declaration = source.IndexOf("Player {", StringComparison.Ordinal);

        JsonElement references = await RequestAtAsync(session, "textDocument/references", uri, source,
            declaration, new { includeDeclaration = true });
        Assert.Equal(7, references.GetArrayLength());
        foreach (int construction in new[]
        {
            source.IndexOf("Player();", StringComparison.Ordinal),
            source.LastIndexOf("Player();", StringComparison.Ordinal),
        })
        {
            JsonElement typeDefinition = await RequestAtAsync(session, "textDocument/typeDefinition", uri,
                source, construction);
            JsonElement location = Assert.Single(typeDefinition.EnumerateArray());
            Assert.Equal(1, location.GetProperty("range").GetProperty("start")
                .GetProperty("line").GetInt32());
        }
    }

    [Fact]
    public async Task WorkspaceKindsAndSemanticTokenDefinitionBitsAreExact()
    {
        const string source = """
            namespace App;
            enum State { Ready }
            interface IService { void InterfaceMethod(); }
            extern void Native();
            struct Box
            {
                public static readonly int Field = 1;
                public Box() {}
                public void Method(int parameter) { int local = parameter; }
            }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("main.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);

        JsonElement workspaceSymbols = Result(await session.HandleRequestAsync("workspace/symbol",
            LspTestProtocol.Json(new { query = "" }), default));
        JsonElement[] published = workspaceSymbols.EnumerateArray().ToArray();
        Assert.Contains(published, item => HasKind(item, "App", 3));               // Namespace
        Assert.Contains(published, item => HasKind(item, "State", 10));            // Enum
        Assert.Contains(published, item => HasKind(item, "Ready", 22));            // EnumMember
        Assert.Contains(published, item => HasKind(item, "IService", 11));         // Interface
        Assert.Contains(published, item => HasKind(item, "Box", 23));              // Struct
        Assert.Contains(published, item => HasKind(item, "Field", 8));             // Field
        Assert.Contains(published, item => HasKind(item, "Box", 9));               // Constructor
        Assert.DoesNotContain(published,
            item => item.GetProperty("name").GetString() == "__init_fields");

        JsonElement tokens = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        var decoded = DecodeTokens(source, tokens.GetProperty("data"));
        Assert.Equal(1, decoded.Single(token => token.Text == "Native").Modifiers);
        Assert.Equal(17, decoded.Single(token => token.Text == "InterfaceMethod").Modifiers); // declaration + abstract
        Assert.Equal(3, decoded.Single(token => token.Text == "State").Modifiers);
        Assert.Equal(15, decoded.Single(token => token.Text == "Field").Modifiers);
        Assert.Equal(3, decoded.Single(token => token.Text == "Method").Modifiers);
        Assert.Equal(1, decoded.First(token => token.Text == "parameter").Modifiers);
        Assert.Equal(3, decoded.Single(token => token.Text == "local").Modifiers);
    }

    [Fact]
    public async Task GenericStructIndexerAndSetterValueHaveExactSemanticTokenKinds()
    {
        const string source = """
            namespace App;
            struct List<T>
            {
                T[] array;
                public int size;
                public T this[int index]
                {
                    get { return array[index]; }
                    set { array[index] = value; }
                }
                public int Size
                {
                    get { return size; }
                    set { size = value; }
                }
                public List(int capacity) { array = new T[capacity]; }
            }
            void Use() { List<int>* list = new List<int>(10); }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("main.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);

        JsonElement response = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        var tokens = DecodeTokens(source, response.GetProperty("data"));

        var lists = tokens.Where(token => token.Text == "List").ToArray();
        Assert.Equal(4, lists.Length);
        Assert.All(lists, token => Assert.Equal(1, token.Type)); // type and constructor spellings share a color
        Assert.Equal(21, tokens.Single(token => token.Text == "this").Type); // expression keyword
        Assert.All(tokens.Where(token => token.Text is "get" or "set"),
            token => Assert.Equal(21, token.Type));
        Assert.Equal(2, tokens.Count(token => token.Text == "value"));
        Assert.All(tokens.Where(token => token.Text == "value"),
            token => Assert.Equal(14, token.Type)); // contextual modifier
    }

    [Fact]
    public async Task GenericTypeArgumentsReceiveSemanticTokensInDeclarationsAndConstruction()
    {
        const string source = """
            namespace App;
            struct Ptr {}
            struct Storage<T> { public Storage(T& reference) {} }
            void Use(Ptr& reference)
            {
                Storage<Ptr>* strg = new Storage<Ptr>(reference);
            }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("main.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);

        JsonElement response = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        var tokens = DecodeTokens(source, response.GetProperty("data"));
        var pointers = tokens.Where(token => token.Text == "Ptr").ToArray();
        Assert.Equal(4, pointers.Length);
        Assert.All(pointers, token => Assert.Equal(1, token.Type));
    }

    [Theory]
    [InlineData("Ptr", "Ptr", 1)]
    [InlineData("Storage<Ptr>", "Ptr", 1)]
    [InlineData("Ptr*", "Ptr", 1)]
    [InlineData("Ptr[]", "Ptr", 1)]
    [InlineData("IValue<Ptr>", "Ptr", 1)]
    [InlineData("IValue<Ptr>", "IValue", 2)]
    [InlineData("State", "State", 3)]
    [InlineData("T", "T", 13)]
    public async Task GenericTypeArgumentsPreserveTheirSemanticTokenKinds(
        string argument, string name, int expectedType)
    {
        string source = $$"""
            namespace App;
            struct Ptr {}
            enum State { Ready }
            interface IValue<TValue> {}
            struct Storage<TValue> { public Storage() {} }
            void Use<T>()
            {
                Storage<{{argument}}>* strg = new Storage<{{argument}}>();
            }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("main.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);

        JsonElement response = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        var tokens = DecodeTokens(source, response.GetProperty("data"));
        var arguments = tokens.Where(token => token.Text == name).ToArray();
        Assert.Equal(3, arguments.Length); // declaration and both generic arguments
        Assert.All(arguments, token => Assert.Equal(expectedType, token.Type));
        int modifiers = expectedType == 2 ? (int)ClassificationModifiers.Abstract : 0;
        Assert.All(arguments.Skip(1), token => Assert.Equal(modifiers, token.Modifiers));
    }

    [Fact]
    public async Task GenericParameterValueConstructionIsExposedAsAConstructor()
    {
        const string source = """
            namespace App;
            template VectorLike { VectorLike(float x, float y, float z); }
            T Create<T>(float x, float y, float z) where T : VectorLike
            {
                return T(x, y, z);
            }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("main.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);

        JsonElement response = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        var tokens = DecodeTokens(source, response.GetProperty("data"));
        Assert.Single(tokens, token => token.Text == "T" && token.Type == 1); // constructor use

        int construction = source.LastIndexOf("T(x", StringComparison.Ordinal);
        JsonElement hover = await RequestAtAsync(session, "textDocument/hover", uri, source, construction);
        Assert.Contains("VectorLike(float x, float y, float z)",
            hover.GetProperty("contents").GetProperty("value").GetString());
    }

    [Fact]
    public async Task ConstructorAndDestructorUseTheSameTypeSemanticTokenGroup()
    {
        const string source = "namespace App; struct Resource { Resource() {} ~Resource() {} }";
        using var directory = new TestDirectory();
        string file = directory.Write("main.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);

        JsonElement response = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        var tokens = DecodeTokens(source, response.GetProperty("data"));

        Assert.Equal(3, tokens.Count(token => token.Text == "Resource" && token.Type == 1));
    }

    [Fact]
    public async Task ThisConstructorInitializersReceiveTheSelectedConstructorSemanticToken()
    {
        const string source = """
            namespace App;
            struct String
            {
                public String() : this(0, 0) {}
                public String(int length, int capacity) {}
                public String(byte marker) : this(0,) {}
            }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("main.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);

        JsonElement response = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        var tokens = DecodeTokens(source, response.GetProperty("data"));

        var thisTokens = tokens.Where(token => token.Text == "this").ToArray();
        Assert.Equal(2, thisTokens.Length);
        Assert.Single(thisTokens, token => token.Type == 1);

        int initializer = source.IndexOf("this(0, 0)", StringComparison.Ordinal);
        JsonElement hover = await RequestAtAsync(session, "textDocument/hover", uri, source, initializer);
        Assert.Contains("String(int length, int capacity)",
            hover.GetProperty("contents").GetProperty("value").GetString());

        JsonElement definition = await RequestAtAsync(session, "textDocument/definition", uri,
            source, initializer);
        JsonElement target = Assert.Single(definition.EnumerateArray());
        Assert.Equal(4, target.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());

        JsonElement signature = await RequestAtAsync(session, "textDocument/signatureHelp", uri,
            source, initializer + "this(".Length);
        Assert.Contains("String(int length, int capacity)", signature.GetProperty("signatures")[0]
            .GetProperty("label").GetString());

        int incompleteInitializer = source.IndexOf("this(0,)", StringComparison.Ordinal);
        JsonElement incompleteSignature = await RequestAtAsync(session, "textDocument/signatureHelp", uri,
            source, incompleteInitializer + "this(0,".Length);
        Assert.Contains(incompleteSignature.GetProperty("signatures").EnumerateArray(), candidate =>
            candidate.GetProperty("label").GetString() == "String(int length, int capacity)");
        Assert.Equal(1, incompleteSignature.GetProperty("activeParameter").GetInt32());

        Compilation compilation = Compilation.Create(SourceText.From(source, "constructors.xe"));
        SyntaxTree tree = Assert.Single(compilation.SyntaxTrees);
        SemanticModel model = compilation.GetSemanticModel(tree);
        ConstructorDeclarationSyntax declaration = SyntaxNavigator.DescendantNodesAndSelf(tree.Root)
            .OfType<ConstructorDeclarationSyntax>().First();
        FunctionSymbol declared = Assert.IsType<FunctionSymbol>(model.GetDeclaredSymbol(declaration));
        Assert.Same(declared, model.GetSymbolInfo(declaration).Symbol);
        FunctionSymbol selected = Assert.IsType<FunctionSymbol>(
            model.GetSymbolInfoAtPosition(tree, initializer).Symbol);
        Assert.NotSame(declared, selected);
        Assert.Equal(2, selected.Parameters.Length);
    }

    [Fact]
    public async Task IncompleteMemberAccessKeepsCompletionTokensAndTheFollowingFunction()
    {
        const string source = """
            namespace App;
            struct Item { public int Field; }
            void Broken(Item item) { item.
            T Next<T>(T count) { return count; }
            """;
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        int cursor = source.IndexOf("item.", StringComparison.Ordinal) + "item.".Length;
        JsonElement completion = await RequestAtAsync(session, "textDocument/completion", uri, source, cursor);
        Assert.Contains("Field", Labels(completion));
        JsonElement hover = await RequestAtAsync(session, "textDocument/hover", uri, source,
            source.IndexOf("Next", StringComparison.Ordinal));
        Assert.Contains("Next<T>(T count)", hover.GetProperty("contents").GetProperty("value").GetString());
        JsonElement tokens = Result(await session.HandleRequestAsync("textDocument/semanticTokens/full",
            LspTestProtocol.Json(new { textDocument = new { uri } }), default));
        Assert.Contains(DecodeTokens(source, tokens.GetProperty("data")),
            token => token.Text == "Next" && LspCoreIntelligence.SemanticTokenTypes[token.Type] == "function");
    }

    [Fact]
    public async Task HoverAndPrepareRenameUseTheResolvedOccurrenceAtTheClosingIdentifierBoundary()
    {
        const string source = "namespace App; int Calc() { return 1; } int Use() { return Calc(); }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        foreach (int start in new[] { source.IndexOf("Calc", StringComparison.Ordinal),
                     source.LastIndexOf("Calc", StringComparison.Ordinal) })
        {
            foreach (string method in new[] { "textDocument/hover", "textDocument/prepareRename" })
            {
                JsonElement result = await RequestAtAsync(session, method, uri, source, start + "Calc".Length);
                JsonElement range = result.GetProperty("range");
                Assert.Equal(start, range.GetProperty("start").GetProperty("character").GetInt32());
                Assert.Equal(start + 4, range.GetProperty("end").GetProperty("character").GetInt32());
            }
        }
    }

    [Fact]
    public async Task ConstructedInterfacePropertyNavigatesToTheDeclarationAndSubstitutedType()
    {
        const string source = """
            namespace App;
            struct Item { }
            interface Box<T> { T Current { get; } }
            Item Read(Box<Item> box) { return box.Current; }
            """;
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        int use = source.LastIndexOf("Current", StringComparison.Ordinal);
        foreach (var (method, expected) in new[]
        {
            ("textDocument/definition", "Current"),
            ("textDocument/typeDefinition", "Item"),
        })
        {
            JsonElement response = await RequestAtAsync(session, method, uri, source, use);
            JsonElement target = Assert.Single(response.EnumerateArray());
            Assert.Equal(uri, target.GetProperty("uri").GetString());
            var position = LspTextCoordinates.ToPosition(SourceText.From(source),
                source.IndexOf(expected, StringComparison.Ordinal));
            JsonElement start = target.GetProperty("range").GetProperty("start");
            Assert.Equal(position.Line, start.GetProperty("line").GetInt32());
            Assert.Equal(position.Character, start.GetProperty("character").GetInt32());
        }
        JsonElement references = await RequestAtAsync(session, "textDocument/references", uri, source,
            source.IndexOf("Current", StringComparison.Ordinal), new { includeDeclaration = false });
        JsonElement occurrence = Assert.Single(references.EnumerateArray());
        Assert.Equal(3, occurrence.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
    }

    [Fact]
    public async Task BaseConstructorInitializersExposeTheSelectedBaseConstructorSemantics()
    {
        const string source = """
            namespace App;
            struct Base
            {
                public Base(int value, int other) {}
                private Base(bool secret) {}
            }
            struct Derived : Base
            {
                public Derived() : base(0, 0) {}
                public Derived(byte marker) : base(0,) {}
            }
            """;
        using var directory = new TestDirectory();
        string file = directory.Write("main.xe", source);
        string uri = DocumentUri.FromPath(file).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        int initializer = source.IndexOf("base(0, 0)", StringComparison.Ordinal);

        JsonElement hover = await RequestAtAsync(session, "textDocument/hover", uri, source, initializer);
        Assert.Contains("Base(int value, int other)",
            hover.GetProperty("contents").GetProperty("value").GetString());
        JsonElement signature = await RequestAtAsync(session, "textDocument/signatureHelp", uri,
            source, initializer + "base(".Length);
        Assert.Contains("Base(int value, int other)", signature.GetProperty("signatures")[0]
            .GetProperty("label").GetString());
        Assert.Single(signature.GetProperty("signatures").EnumerateArray());
        JsonElement definition = await RequestAtAsync(session, "textDocument/definition", uri,
            source, initializer);
        JsonElement target = Assert.Single(definition.EnumerateArray());
        Assert.Equal(3, target.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());

        int incomplete = source.IndexOf("base(0,)", StringComparison.Ordinal);
        JsonElement incompleteSignature = await RequestAtAsync(session, "textDocument/signatureHelp", uri,
            source, incomplete + "base(0,".Length);
        Assert.Contains(incompleteSignature.GetProperty("signatures").EnumerateArray(), candidate =>
            candidate.GetProperty("label").GetString() == "Base(int value, int other)");
        Assert.Equal(1, incompleteSignature.GetProperty("activeParameter").GetInt32());
    }

    private static string Project(string name) => $"""
        [project]
        name = "{name}"
        type = "static-library"
        [source]
        root = "src"
        """;

    private static async Task<LanguageServerSession> CreateSessionAsync(string uri,
        string? workspacePath, string source, LanguageServerRuntimeHooks? runtimeHooks = null)
    {
        var session = new LanguageServerSession((_, _) => Task.CompletedTask,
            diagnosticDebounce: TimeSpan.Zero, runtimeHooks: runtimeHooks);
        object options = workspacePath is null
            ? new { rootUri = uri }
            : new { rootUri = uri, initializationOptions = new { workspacePath } };
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(options), default);
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
        {
            textDocument = new { uri, version = 1, text = source },
        }), default);
        return session;
    }

    private static Task ChangeAsync(LanguageServerSession session, string uri, string source, int version) =>
        session.HandleNotificationAsync("textDocument/didChange", LspTestProtocol.Json(new
        {
            textDocument = new { uri, version },
            contentChanges = new[] { new { text = source } },
        }), default);

    [Theory]
    [InlineData("B")]
    [InlineData("Box")]
    public async Task AliasAndUnderlyingTypeHaveIndependentRenameEdits(string alias)
    {
        string Source(string spelling, string declaration) =>
            $"using {spelling} = App.{declaration}; namespace App; struct {declaration} {{ public {declaration}(int x) {{}} }} " +
            $"{spelling} Use() {{ return {spelling}(1); }} // Box";
        string source = Source(alias, "Box");
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        int aliasUse = source.IndexOf("return ", StringComparison.Ordinal) + 7;
        var renameAlias = await RequestAtAsync(session, "textDocument/rename", uri, source, aliasUse, newName: "Local");
        Assert.Equal(Source("Local", "Box"), ApplyEdits(source, renameAlias.GetProperty("changes").GetProperty(uri)));
        int typeDeclaration = source.IndexOf("struct ", StringComparison.Ordinal) + 7;
        var renameType = await RequestAtAsync(session, "textDocument/rename", uri, source, typeDeclaration, newName: "Crate");
        Assert.Equal(Source(alias, "Crate"), ApplyEdits(source, renameType.GetProperty("changes").GetProperty(uri)));
        var references = await RequestAtAsync(session, "textDocument/references", uri, source, aliasUse,
            new { includeDeclaration = true });
        Assert.Equal(3, references.GetArrayLength());
        var hover = await RequestAtAsync(session, "textDocument/hover", uri, source, source.IndexOf("1);", StringComparison.Ordinal));
        Assert.Contains("int", hover.GetProperty("contents").GetProperty("value").GetString());
    }

    [Fact]
    public async Task RenameRejectsCaptureOfParameterInsideNestedBlock()
    {
        const string source = "namespace App; int F(int outer) { { int inner = 1; return inner + outer; } }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        await Assert.ThrowsAsync<JsonRpcException>(() => RequestAtAsync(session, "textDocument/rename", uri, source,
            source.IndexOf("outer", StringComparison.Ordinal), newName: "inner"));
    }

    [Fact]
    public async Task TypeRenamePreservesDelegatingConstructorKeyword()
    {
        const string source = "namespace App; struct Box { public Box(int x) {} public Box() : this(1) {} }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        var change = await RequestAtAsync(session, "textDocument/rename", uri, source, source.IndexOf("Box",
            StringComparison.Ordinal), newName: "Crate");
        Assert.Equal(source.Replace("Box", "Crate", StringComparison.Ordinal),
            ApplyEdits(source, change.GetProperty("changes").GetProperty(uri)));
        await Assert.ThrowsAsync<JsonRpcException>(() => RequestAtAsync(session, "textDocument/prepareRename", uri,
            source, source.IndexOf("this", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("struct Box { public int field; public int Test(int value) { return field + value; } }", "field", "value")]
    [InlineData("int Helper() { return 1; } int Use(function int() Other) { return Helper(); }", "Helper", "Other")]
    [InlineData("int Helper() { return 2; } struct S { public int method() { return 1; } public int Run() { return Helper(); } }",
        "method", "Helper")]
    public async Task RenameRejectsUnqualifiedMemberOrFunctionCapturedByLocal(string body, string oldName, string newName)
    {
        string source = "namespace App; " + body;
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        await Assert.ThrowsAsync<JsonRpcException>(() => RequestAtAsync(session, "textDocument/rename", uri, source,
            source.IndexOf(oldName, StringComparison.Ordinal), newName: newName));
    }

    [Theory]
    [InlineData("using B = App.Box; namespace App; struct Box {} B F<T>(B arg) { return arg; }", "B", "T")]
    [InlineData("using B = App.Box; namespace App; struct Box {} struct Other {} Other F(Other arg) { return arg; }", "Other", "B")]
    public async Task RenameRejectsCaptureInTypeAnnotation(string source, string oldName, string newName)
    {
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var session = await CreateSessionAsync(uri, null, source);
        await Assert.ThrowsAsync<JsonRpcException>(() => RequestAtAsync(session, "textDocument/rename", uri, source,
            source.IndexOf(oldName, StringComparison.Ordinal), newName: newName));
    }

    [Theory]
    [InlineData("Read", "function int()", true)]
    [InlineData("Core.Read", "function int()", false)]
    [InlineData("Read", "int", false)]
    public async Task DependencyRenameChecksConsumerLookup(string invocation, string parameterType, bool captured)
    {
        using var directory = new TestDirectory();
        directory.Write("Core/Core.xeproj", Project("Core"));
        const string core = "namespace Core; public int Read() { return 1; }";
        string coreUri = DocumentUri.FromPath(directory.Write("Core/src/core.xe", core)).AbsoluteUri;
        string manifest = directory.Write("Game/Game.xeproj", """
            [project]
            name = "Game"
            type = "executable"
            [source]
            root = "src"
            [references]
            projects = ["../Core/Core.xeproj"]
            """);
        string game = $"using Core; namespace Game; int F({parameterType} other) {{ return {invocation}(); }}";
        string gameUri = DocumentUri.FromPath(directory.Write("Game/src/game.xe", game)).AbsoluteUri;
        await using var session = await CreateSessionAsync(gameUri, manifest, game);
        Task<JsonElement> Rename() => RequestAtAsync(session, "textDocument/rename", coreUri, core,
            core.IndexOf("Read", StringComparison.Ordinal), newName: "other");
        if (captured) await Assert.ThrowsAsync<JsonRpcException>(Rename);
        else Assert.Equal(game.Replace("Read", "other", StringComparison.Ordinal),
            ApplyEdits(game, (await Rename()).GetProperty("changes").GetProperty(gameUri)));
    }

    private static string[] Labels(JsonElement completion) => completion.GetProperty("items")
        .EnumerateArray().Select(item => item.GetProperty("filterText").GetString()!).ToArray();

    private static void AssertCompletionItem(JsonElement completion, string name, int kind,
        string xenonKind)
    {
        JsonElement item = Assert.Single(completion.GetProperty("items").EnumerateArray().Where(candidate =>
            candidate.GetProperty("filterText").GetString() == name &&
            candidate.GetProperty("kind").GetInt32() == kind));
        Assert.Equal(name, item.GetProperty("label").GetString());
        Assert.Equal(name, item.GetProperty("insertText").GetString());
        Assert.Contains(xenonKind, item.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData(EditorSymbolKind.Namespace, 9)]
    [InlineData(EditorSymbolKind.Struct, 22)]
    [InlineData(EditorSymbolKind.Interface, 8)]
    [InlineData(EditorSymbolKind.Template, 18)]
    [InlineData(EditorSymbolKind.Function, 3)]
    [InlineData(EditorSymbolKind.Method, 3)]
    [InlineData(EditorSymbolKind.Constructor, 4)]
    [InlineData(EditorSymbolKind.Destructor, 24)]
    [InlineData(EditorSymbolKind.Field, 5)]
    [InlineData(EditorSymbolKind.Property, 10)]
    [InlineData(EditorSymbolKind.Indexer, 23)]
    [InlineData(EditorSymbolKind.LocalVariable, 6)]
    [InlineData(EditorSymbolKind.Parameter, 12)]
    [InlineData(EditorSymbolKind.Constant, 21)]
    [InlineData(EditorSymbolKind.TypeParameter, 25)]
    [InlineData(EditorSymbolKind.Enum, 13)]
    [InlineData(EditorSymbolKind.EnumMember, 20)]
    [InlineData(EditorSymbolKind.Type, 22)]
    public void CompletionKindAdapterUsesNativeLspPresentation(EditorSymbolKind kind, int expected)
    {
        Assert.Equal(expected, LspCompletionItemKindAdapter.ToCompletionItemKind(kind));
    }

    private static bool HasKind(JsonElement item, string name, int kind) =>
        item.GetProperty("name").GetString() == name && item.GetProperty("kind").GetInt32() == kind;

    private static IEnumerable<JsonElement> FlattenSymbols(JsonElement symbols)
    {
        foreach (JsonElement symbol in symbols.EnumerateArray())
        {
            yield return symbol;
            if (symbol.TryGetProperty("children", out JsonElement children))
                foreach (JsonElement child in FlattenSymbols(children)) yield return child;
        }
    }

    private static string ApplyEdits(string source, JsonElement edits)
    {
        SourceText text = SourceText.From(source);
        string result = source;
        foreach (JsonElement edit in edits.EnumerateArray().OrderByDescending(item =>
                     LspTextCoordinates.ToOffset(text, new LspPosition(
                         item.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32(),
                         item.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32()))))
        {
            JsonElement range = edit.GetProperty("range");
            int start = LspTextCoordinates.ToOffset(text, new LspPosition(
                range.GetProperty("start").GetProperty("line").GetInt32(),
                range.GetProperty("start").GetProperty("character").GetInt32()));
            int end = LspTextCoordinates.ToOffset(text, new LspPosition(
                range.GetProperty("end").GetProperty("line").GetInt32(),
                range.GetProperty("end").GetProperty("character").GetInt32()));
            result = result[..start] + edit.GetProperty("newText").GetString() + result[end..];
        }
        return result;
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

    private static IReadOnlyList<(string Text, int Type, int Modifiers)> DecodeTokens(
        string source, JsonElement data)
    {
        int line = 0;
        int character = 0;
        string[] lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int[] values = data.EnumerateArray().Select(item => item.GetInt32()).ToArray();
        var result = new List<(string, int, int)>();
        for (int i = 0; i < values.Length; i += 5)
        {
            line += values[i];
            character = values[i] == 0 ? character + values[i + 1] : values[i + 1];
            result.Add((lines[line].Substring(character, values[i + 2]), values[i + 3], values[i + 4]));
        }
        return result;
    }

    private static JsonElement Result(object? value) => JsonSerializer.SerializeToElement(value,
        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
}
