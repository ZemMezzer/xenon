using System.Text.Json;
using System.Text.Json.Nodes;
using Xenon.Compiler.Diagnostics;
using Xenon.Compiler.Semantics;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;
using Xenon.LanguageServer.Protocol;
using Xenon.LanguageServer.Text;
using Xenon.ProjectSystem;
using Xenon.ProjectSystem.LanguageServices;

namespace Xenon.LanguageServer.Tests;

public sealed class DirectFixtureTests
{
    [Fact]
    public Task OptedQueriesUseTypedServicesOnAnIndependentWorkspace() => LanguageFixtureTests.CollectDirectFixtures();

    [Fact]
    public async Task NavigationRenameAndDiagnosticsReadEveryTargetFromItsCurrentDocument()
    {
        using var directory = new TestDirectory();
        var project = directory.Write("Pair.xeproj", "[project]\nname=\"Pair\"\ntype=\"static-library\"\n[source]\nroot=\".\"\n");
        const string library = "namespace Pair;\r\n/*🌔*/ public int Twice(int value) { return value * 2; }";
        const string main = "namespace Pair;\r\nint Read() { return Twice(21); }";
        string libraryPath = directory.Write("lib.xe", library), mainPath = directory.Write("main.xe", main);
        using var workspace = Workspace.Create(project);
        var primary = workspace.CurrentSnapshot.Documents.Single(doc => doc.PhysicalPath == mainPath);
        var libraryDoc = workspace.CurrentSnapshot.Documents.Single(doc => doc.PhysicalPath == libraryPath);
        var applied = workspace.OpenDocument(libraryDoc.Id, "\r\n" + library, new DocumentVersion(1));
        var services = new DocumentLanguageServices(applied, primary.Id);
        int call = main.IndexOf("Twice", StringComparison.Ordinal);
        string libraryUri = DocumentUri.FromPath(libraryPath).AbsoluteUri, mainUri = DocumentUri.FromPath(mainPath).AbsoluteUri;
        int declaringColumn = library.Split('\n')[1].IndexOf("Twice", StringComparison.Ordinal);
        var declaration = new LspRange(new LspPosition(2, declaringColumn), new LspPosition(2, declaringColumn + 5));
        var reference = new LspRange(new LspPosition(1, 20), new LspPosition(1, 25));
        async Task<JsonElement> Query(string method, int at, string? name = null)
        {
            var (_, value) = await LanguageFixtureTests.ExecuteDirect(services, method, at, newName: name);
            Assert.NotNull(value);
            return JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);
        }
        var definition = Assert.Single((await Query("textDocument/definition", call)).EnumerateArray());
        Assert.Equal(libraryUri, definition.GetProperty("uri").GetString());
        Assert.Equal(declaration, definition.GetProperty("range").Deserialize<LspRange>());
        var references = (await Query("textDocument/references", call)).EnumerateArray().ToDictionary(l => l.GetProperty("uri").GetString()!);
        Assert.Equal(declaration, references[libraryUri].GetProperty("range").Deserialize<LspRange>());
        Assert.Equal(reference, references[mainUri].GetProperty("range").Deserialize<LspRange>());
        var changes = (await Query("textDocument/rename", call, "Double")).GetProperty("changes");
        foreach (var (uri, range) in new[] { (mainUri, reference), (libraryUri, declaration) })
        {
            var edit = Assert.Single(changes.GetProperty(uri).EnumerateArray());
            Assert.Equal("Double", edit.GetProperty("newText").GetString());
            Assert.Equal(range, edit.GetProperty("range").Deserialize<LspRange>());
        }
        var tokens = (await LanguageFixtureTests.ExecuteDirect(new DocumentLanguageServices(applied, libraryDoc.Id),
            "textDocument/semanticTokens/full", null)).Value;
        Assert.Contains($"2:{declaringColumn}-{declaringColumn + 5} Twice | function declaration definition",
            Assert.IsType<List<string>>(tokens));
        string broken = main.Replace("Twice(21)", "Missing", StringComparison.Ordinal);
        services = new DocumentLanguageServices(workspace.OpenDocument(primary.Id, broken, new DocumentVersion(1)), primary.Id);
        var diagnostics = (await Query("diagnostics", 0)).EnumerateArray().ToArray();
        Assert.Contains(diagnostics, d => d.GetProperty("uri").GetString() == mainUri &&
            d.GetProperty("range").Deserialize<LspRange>() == new LspRange(new LspPosition(1, 20), new LspPosition(1, 27)) &&
            d.GetProperty("severity").GetInt32() == 1 && d.GetProperty("code").GetString()!.StartsWith("XE", StringComparison.Ordinal) &&
            d.GetProperty("message").GetString()!.Contains("Missing", StringComparison.Ordinal));
    }
}

public sealed class AliasOutlineProtocolTests
{
    [Fact]
    public async Task TaskCompletionOperationsExposeTypedCandidatesOnStdio()
    {
        const string source = """
            namespace Jobs;
            struct Job { public static void operator resolve(Job& job, int value) {} public static void operator reject(Job& job, int error) {} }
            void Work(Job job) { resolve(job, 1); }
            int Other(int value) { return value; }
            void Same(Job job, int resolve, int reject) { resolve(job, 2); reject(job, 3); }
            void Callable(Job job, function void(int)* resolve, function void(int)* reject) { resolve(job, 4); reject(job, 5); (resolve)(6); (reject)(7); }
            """;
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri, capabilities = new { } });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = source } });
        async Task<JsonElement[]> At(int line, int character)
        {
            var response = await client.RequestAsync("textDocument/completion", new { textDocument = new { uri }, position = new { line, character } });
            return response.GetProperty("result").GetProperty("items").EnumerateArray().ToArray();
        }
        var visible = await At(2, 21);
        Assert.Contains(visible, item => item.GetProperty("label").GetString() == "resolve" &&
            item.GetProperty("detail").GetString() == "void operator resolve(Job& job, int value) · function");
        Assert.Contains(visible, item => item.GetProperty("label").GetString() == "reject" &&
            item.GetProperty("detail").GetString() == "void operator reject(Job& job, int error) · function");
        Assert.DoesNotContain(await At(3, 30), item => item.GetProperty("label").GetString() is "resolve" or "reject");
        foreach (int line in new[] { 4, 5 })
        {
            var both = await At(line, source.Split('\n')[line].IndexOf("resolve(job", StringComparison.Ordinal));
            foreach (string name in new[] { "resolve", "reject" })
            {
                var candidates = both.Where(item => item.GetProperty("label").GetString() == name).ToArray();
                Assert.Equal(2, candidates.Length);
                Assert.Contains(candidates, item => item.GetProperty("detail").GetString()!.EndsWith(" · parameter", StringComparison.Ordinal));
                Assert.Contains(candidates, item => item.GetProperty("detail").GetString()!.StartsWith($"void operator {name}(", StringComparison.Ordinal));
            }
        }
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
    }

    [Fact]
    public async Task StructuralTemplateImplementationsReturnTheMatchingSourceMemberOnStdio()
    {
        const string source = """
            namespace Shapes;
            template Shape { int Read(); }
            struct Good { public int Read() { return 1; } }
            struct Wrong { public bool Read() { return true; } }
            struct Box<T> { public T Value; public T Read() { return move Value; } }
            struct Other<T> { public T Value; public T Read() { return move Value; } }
            int Apply<T>(T value) where T : Shape { return value.Read(); }
            int Run(Box<int> box, Other<bool> wrong) { return Apply<Box<int>>(box); }
            """;
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri, capabilities = new { } });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = source } });
        foreach (var (line, token, matches) in new[] { (1, "Shape", new[] { "Good", "Box" }), (1, "Read", new[] { "Read", "Read" }), (6, "Read", new[] { "Read", "Read" }) })
        {
            var lines = source.Split('\n');
            var response = await client.RequestAsync("textDocument/implementation", new { textDocument = new { uri }, position = new { line, character = lines[line].IndexOf(token, StringComparison.Ordinal) } });
            var targets = response.GetProperty("result").EnumerateArray().ToArray();
            Assert.All(targets, target => Assert.Equal(uri, target.GetProperty("uri").GetString()));
            var expected = new[] { 2, 4 }.Select((targetLine, i) =>
            {
                int start = lines[targetLine].IndexOf(matches[i], StringComparison.Ordinal);
                return new LspRange(new LspPosition(targetLine, start), new LspPosition(targetLine, start + matches[i].Length));
            });
            Assert.Equal(expected, targets.Select(target => target.GetProperty("range").Deserialize<LspRange>()).OrderBy(range => range.Start.Line));
        }
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
    }

    [Fact]
    public async Task ClosedInterfaceMemberImplementationsUseTheReceiverOnStdio()
    {
        const string source = """
            interface Read<T> { T Get(); T Current { get; } T this[int key] { get; } }
            struct Numbers : Read<int> { public int Get() { return 1; } public int Current { get { return 1; } } public int this[int key] { get { return key; } } }
            struct Flags : Read<bool> { public bool Get() { return true; } public bool Current { get { return true; } } public bool this[int key] { get { return true; } } }
            int Use(Read<int>& v) { return v.Get() + v.Current + v[0]; }
            """;
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri, capabilities = new { } });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = source } });
        var lines = source.Split('\n');
        foreach (string member in new[] { "Get", "Current", "this" })
        foreach (int line in new[] { 0, 3 })
        {
            string token = line == 3 && member == "this" ? "[" : member;
            var response = await client.RequestAsync("textDocument/implementation", new { textDocument = new { uri }, position = new { line, character = lines[line].IndexOf(token, StringComparison.Ordinal) } });
            var targets = response.GetProperty("result").EnumerateArray().ToArray();
            Assert.All(targets, target => Assert.Equal(uri, target.GetProperty("uri").GetString()));
            var expected = (line == 3 ? new[] { 1 } : new[] { 1, 2 }).Select(targetLine =>
            {
                int start = lines[targetLine].IndexOf(member, StringComparison.Ordinal);
                return new LspRange(new LspPosition(targetLine, start), new LspPosition(targetLine, start + member.Length));
            });
            Assert.Equal(expected, targets.Select(target => target.GetProperty("range").Deserialize<LspRange>()).OrderBy(range => range.Start.Line));
        }
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
    }

    [Fact]
    public async Task GenericConstraintsAreIncludedInDocumentSymbolDetail()
    {
        const string source = "namespace Bounds;\ninterface View {}\nvoid Use<T>(T& value) where T : View {}";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri, capabilities = new { textDocument = LspTestProtocol.HierarchicalDocumentSymbols } });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = source } });
        var response = await client.RequestAsync("textDocument/documentSymbol", new { textDocument = new { uri } });
        var children = Assert.Single(response.GetProperty("result").EnumerateArray()).GetProperty("children");
        var function = Assert.Single(children.EnumerateArray(), item => item.GetProperty("name").GetString() == "Use");
        Assert.Equal("void Use<T>(T& value) where T : View", function.GetProperty("detail").GetString());
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
    }

    [Fact]
    public async Task ClosedInterfaceImplementationsExcludeOtherInstantiationsOnTheWire()
    {
        const string source = "interface View<T> {}\nstruct One : View<int> {}\nstruct Two : View<bool> {}\nvoid Use(View<int>& value) {}";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri, capabilities = new { } });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = source } });
        async Task<int[]> At(int line, int character)
        {
            var response = await client.RequestAsync("textDocument/implementation", new { textDocument = new { uri }, position = new { line, character } });
            return response.GetProperty("result").EnumerateArray().Select(item =>
            {
                Assert.Equal(uri, item.GetProperty("uri").GetString());
                return item.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32();
            }).Order().ToArray();
        }
        Assert.Equal([1], await At(3, 9));
        Assert.Equal([1, 2], await At(0, 11));
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
    }

    [Fact]
    public async Task FileAliasIsATopLevelSymbolWhenItPrecedesTheTargetNamespace()
    {
        using var directory = new TestDirectory();
        const string source = "using View = Demo.I;\nnamespace Demo;\npublic interface I { int Read(); }";
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri,
            capabilities = new { textDocument = LspTestProtocol.HierarchicalDocumentSymbols } });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = source } });
        var symbols = (await client.RequestAsync("textDocument/documentSymbol", new { textDocument = new { uri } }))
            .GetProperty("result").EnumerateArray().ToArray();
        var alias = Assert.Single(symbols, item => item.GetProperty("name").GetString() == "View");
        Assert.Equal(11, alias.GetProperty("kind").GetInt32());
        Assert.Equal(new LspRange(new LspPosition(0, 6), new LspPosition(0, 10)), alias.GetProperty("selectionRange").Deserialize<LspRange>());
        var ns = Assert.Single(symbols, item => item.GetProperty("name").GetString() == "Demo");
        Assert.DoesNotContain(ns.GetProperty("children").EnumerateArray(), child => child.GetProperty("name").GetString() == "View");
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
    }
}

public sealed partial class LanguageFixtureTests
{
    internal static async Task CollectDirectFixtures()
    {
        string? output = Environment.GetEnvironmentVariable("XENON_DIRECT_RESULTS");
        // Other fixture collectors pass their own run context into dotnet test.
        // Only the direct collector writes an envelope for this adapter.
        var run = output is null ? null : RunIdentity.Parse(Environment.GetEnvironmentVariable("XENON_FEATURE_RUN_ID"),
            Environment.GetEnvironmentVariable("XENON_FEATURE_INPUT_HASH"));
        if (output is not null && (run is null || !Directory.Exists(output)))
            throw new InvalidOperationException("Typed collection requires a fresh run and XENON_DIRECT_RESULTS directory.");
        foreach (var row in Cases())
        {
            var name = (string)row[0];
            var fixture = ReadFixture(name, out var bytes);
            if (!fixture.Steps.Any(s => s.Queries.Any(q => q.Direct))) continue;
            using var directory = new TestDirectory();
            var sources = WriteFixture(fixture, directory);
            using var workspace = Workspace.Create(directory.PathOf(fixture.Entry));
            var executed = new List<ExecutedQuery>();
            var observations = new JsonObject();
            for (int stepIndex = 0; stepIndex < fixture.Steps.Length; stepIndex++)
            {
                var step = fixture.Steps[stepIndex];
                var path = Path.GetFullPath(directory.PathOf(step.File));
                var marked = sources[step.File] = step.Text is null ? sources[step.File] : MarkedText.Parse(step.Text);
                var documents = workspace.CurrentSnapshot.Documents.Where(d => d.PhysicalPath == path).ToArray();
                Assert.True(documents.Length == 1, $"{name} step {stepIndex} needs one document for {step.File}, found {documents.Length}.");
                var doc = documents[0];
                var version = new DocumentVersion(doc.Version.Value + 1);
                var snapshot = doc.IsOpen ? workspace.ApplyDocumentChanges(doc.Id, doc.Version, version,
                    [new DocumentTextChange(new TextSpan(0, doc.EffectiveText.Length), marked.Source.Text)]) :
                    workspace.OpenDocument(doc.Id, marked.Source.Text, version);
                var services = new DocumentLanguageServices(snapshot, doc.Id);
                foreach (var query in step.Queries.Where(q => q.Direct))
                {
                    int? offset = query.At is null ? null : marked.Offsets[query.At];
                    var (method, value) = await ExecuteDirect(services, query.Method, offset, query.Search, query.NewName);
                    observations.Add(query.Id, NormalizeResult(query.Method, JsonSerializer.SerializeToElement(value, Json), directory.Path));
                    executed.Add(new ExecutedQuery(query.Id, method, step.File, stepIndex));
                }
            }
            if (run is not null)
                File.WriteAllText(Path.Combine(output!, name + ".json"),
                    run.Report(name, bytes, executed, observations.ToJsonString(Json), "languageServices"));
        }
    }

    internal static async Task<(string Method, object? Value)> ExecuteDirect(DocumentLanguageServices services,
        string query, int? offset, string? search = null, string? newName = null)
    {
        var source = services.Document.EffectiveText;
        int position = offset ?? 0;
        LspRange Range(TextSpan span) => LspTextCoordinates.ToRange(source, span);
        LspLocation Navigate(TextLocation item) => new(DocumentUri.FromPath(item.Path).AbsoluteUri,
            LspTextCoordinates.ToRange(item.Source, item.Span));
        LspLocation Locate(SourceReference item) => new(DocumentUri.FromPath(item.Path).AbsoluteUri,
            LspTextCoordinates.ToRange(services.Snapshot.GetDocument(item.DocumentId).EffectiveText, item.Span));
        switch (query)
        {
            case "textDocument/hover":
                var hover = await services.GetHoverAsync(position);
                return ("GetHoverAsync", hover is null ? null : new { contents = new { kind = "markdown",
                    value = "```xenon\n" + hover.Display + "\n```" + HoverDocumentation(hover.Documentation) }, range = Range(hover.Span) });
            case "textDocument/definition":
            case "textDocument/typeDefinition":
                bool type = query == "textDocument/typeDefinition";
                var definitions = await services.GetDefinitionAsync(position, type);
                return (type ? "GetDefinitionAsync(typeDefinition:true)" : "GetDefinitionAsync", definitions?.Select(Navigate).ToArray());
            case "textDocument/implementation":
                return ("GetImplementationsAsync", (await services.GetImplementationsAsync(position)).Select(Navigate).ToArray());
            case "textDocument/references":
                return ("GetReferencesAsync", (await services.GetReferencesAsync(position, includeDeclaration: true)).Select(Navigate).ToArray());
            case "textDocument/rename":
                ArgumentNullException.ThrowIfNull(newName);
                try
                {
                    var edits = await services.GetRenameLocationsAsync(position, newName);
                    return ("GetRenameLocationsAsync", new { changes = edits.Select(Locate).GroupBy(item => item.Uri)
                        .ToDictionary(group => group.Key, group => group.Select(item => new { item.Range, newText = newName }).ToArray()) });
                }
                catch (RenameException ex)
                {
                    return ("GetRenameLocationsAsync", new { exception = nameof(RenameException), message = ex.Message });
                }
            case "textDocument/signatureHelp":
                var help = await services.GetSignatureHelpAsync(position);
                return ("GetSignatureHelpAsync", help is null ? null : new { help.ActiveSignature, help.ActiveParameter,
                    signatures = help.Candidates.Select(candidate => new { label = candidate.Display,
                        documentation = Markup(candidate.Symbol?.Documentation),
                        parameters = candidate.Parameters.Select(p => new { label = p.Display, documentation =
                            p.Documentation is { Length: > 0 } description ? new LspMarkupContent("markdown", description) : null }).ToArray() }).ToArray() });
            case "textDocument/completion":
                var candidates = await services.GetCompletionsAsync(position);
                return ("GetCompletionsAsync", new { isIncomplete = false, items = candidates.Select(item => new { label = item.Name,
                    kind = item.Kind is { } category ? LspCompletionItemKindAdapter.ToCompletionItemKind(category) :
                        SyntaxFacts.IsPrimitiveTypeKeyword(SyntaxFacts.GetKeywordKind(item.Name)) ? 22 : 14,
                    detail = item.Kind is { } symbolKind ? item.Detail + " · " + LspCompletionItemKindAdapter.XenonKindName(symbolKind) : item.Detail,
                    documentation = Markup(item.Documentation)
                }).ToArray() });
            case "textDocument/documentSymbol":
                var outline = await services.GetDocumentSymbolsAsync();
                return ("GetDocumentSymbolsAsync", outline.Select(item => LspCoreIntelligence.DocumentSymbol(item, source)).ToArray());
            case "workspace/symbol":
                var entries = await DocumentLanguageServices.GetWorkspaceSymbolsAsync(services.Snapshot, search ?? "", default);
                return ("GetWorkspaceSymbolsAsync", entries.Select(item => new { item.Name, kind = OutlineKind(item.EditorKind),
                    location = Locate(item.Declaration),
                    containerName = item.QualifiedName.LastIndexOf('.') is var i && i >= 0 ? item.QualifiedName[..i] : null }).ToArray());
            case "diagnostics":
                var diagnostics = await services.GetDiagnosticsAsync();
                return ("GetDiagnosticsAsync", diagnostics.Select(d => new { code = d.Id, d.Message,
                    severity = d.Severity switch { DiagnosticSeverity.Error => 1, DiagnosticSeverity.Warning => 2,
                        _ => throw new ArgumentOutOfRangeException(nameof(d.Severity)) },
                    range = Navigate(d.Location).Range, uri = Navigate(d.Location).Uri }).ToArray());
            case "textDocument/semanticTokens/full":
                var classifications = await services.GetSemanticClassificationsAsync();
                var tokens = new List<string>();
                foreach (var classified in classifications)
                {
                    var range = Range(classified.Span);
                    if (range.Start.Line != range.End.Line) continue;
                    var flags = Enum.GetValues<ClassificationModifiers>().Where(flag => flag != ClassificationModifiers.None &&
                        classified.Modifiers.HasFlag(flag)).Select(flag => JsonNamingPolicy.CamelCase.ConvertName(flag.ToString()));
                    string kind = JsonNamingPolicy.CamelCase.ConvertName(classified.Kind.ToString());
                    string spelling = source.Text.Substring(classified.Span.Start, classified.Span.Length);
                    tokens.Add($"{range.Start.Line}:{range.Start.Character}-{range.End.Character} {spelling} | {string.Join(" ", flags.Prepend(kind))}");
                }
                return ("GetSemanticClassificationsAsync", tokens);
            case "inlayHints":
            case "textDocument/inlayHint":
                var span = offset is null ? new TextSpan(0, source.Length) : new TextSpan(position, 0);
                var hints = await services.GetInlayHintsAsync(span);
                return ("GetInlayHintsAsync", hints.Select(h => new { position = FormatPoint(LspTextCoordinates.ToPosition(source, h.Position)),
                    label = ": " + h.Type, kind = 1 }).ToArray());
            default: throw new InvalidDataException("Unsupported typed service query: " + query);
        }
    }

    private static string FormatPoint(LspPosition point) => $"{point.Line}:{point.Character}";

    private static LspMarkupContent? Markup(SymbolDocumentation? documentation)
    {
        string value = HoverDocumentation(documentation).TrimStart('\n');
        return value.Length == 0 ? null : new LspMarkupContent("markdown", value);
    }

    private static string HoverDocumentation(SymbolDocumentation? doc)
    {
        if (doc is null) return string.Empty;
        var sections = new List<string>();
        if (doc.Summary is { Length: > 0 } summary) sections.Add(summary);
        if (doc.Returns is { Length: > 0 } returns) sections.Add("**Returns:** " + returns);
        if (doc.Remarks is { Length: > 0 } remarks) sections.Add("**Remarks:** " + remarks);
        return sections.Count == 0 ? string.Empty : "\n\n" + string.Join("\n\n", sections);
    }

    private static int OutlineKind(EditorSymbolKind kind) => kind switch
    {
        EditorSymbolKind.Namespace => 3, EditorSymbolKind.Struct => 23,
        EditorSymbolKind.Interface or EditorSymbolKind.Template => 11, EditorSymbolKind.Enum => 10,
        EditorSymbolKind.EnumMember => 22, EditorSymbolKind.Function or EditorSymbolKind.Destructor => 12,
        EditorSymbolKind.Method => 6, EditorSymbolKind.Constructor => 9,
        EditorSymbolKind.Property or EditorSymbolKind.Indexer => 7, EditorSymbolKind.Field => 8,
        EditorSymbolKind.Constant => 14, EditorSymbolKind.LocalVariable or EditorSymbolKind.Parameter => 13,
        EditorSymbolKind.TypeParameter => 26, EditorSymbolKind.Type => 5, EditorSymbolKind.Unclassified => 19,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
