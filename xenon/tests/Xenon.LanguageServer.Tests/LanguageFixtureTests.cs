using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Xenon.Compiler;
using Xenon.Compiler.Libraries;
using Xenon.Compiler.Text;
using Xenon.LanguageServer.Protocol;
using Xenon.LanguageServer.Text;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Semantics;
using Xenon.Compiler.Syntax;
using Xenon.ProjectSystem.LanguageServices;

namespace Xenon.LanguageServer.Tests;

public sealed partial class LanguageFixtureTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    public static IEnumerable<object[]> Cases() => Directory.GetFiles(Fixtures, "*.fixture.json")
        .Order(StringComparer.Ordinal).Select(path => new object[] { Path.GetFileName(path)[..^".fixture.json".Length] });

    [Fact]
    public void RegisteredScenariosExerciseEveryConcreteSyntaxNode()
    {
        using var registry = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "language-feature-registry.json")));
        var names = registry.RootElement.GetProperty("features").EnumerateArray()
            .SelectMany(feature => feature.GetProperty("anchors").EnumerateArray())
            .Select(anchor => anchor.GetProperty("fixture").GetString()!).Distinct();
        var observed = new HashSet<Type>();
        foreach (var name in names)
        {
            var fixture = JsonSerializer.Deserialize<Fixture>(File.ReadAllText(Path.Combine(Fixtures, name + ".fixture.json")), Json)!;
            var sources = fixture.Files.Where(pair => Path.GetExtension(pair.Key) == ".xe").Select(pair => pair.Value)
                .Concat(fixture.Steps.Where(step => step.Text is not null).Select(step => step.Text!))
                .Concat(fixture.Libraries?.Values.AsEnumerable() ?? []);
            foreach (string source in sources)
            {
                var tree = SyntaxTree.Parse(MarkedText.Parse(source).Source);
                foreach (var node in SyntaxNavigator.DescendantNodesAndSelf(tree.Root))
                    observed.Add(node.GetType());
            }
        }
        var concrete = typeof(SyntaxNode).Assembly.GetTypes().Where(type => !type.IsAbstract && type.IsSubclassOf(typeof(SyntaxNode)));
        Assert.Empty(concrete.Except(observed).Select(type => type.Name).Order());
    }

    private static Fixture ReadFixture(string name, out byte[] fixtureBytes)
    {
        fixtureBytes = File.ReadAllBytes(Path.Combine(Fixtures, name + ".fixture.json"));
        using var fixtureInput = new MemoryStream(fixtureBytes);
        return JsonSerializer.Deserialize<Fixture>(fixtureInput, Json)!;
    }

    private static Dictionary<string, MarkedText> WriteFixture(Fixture fixture, TestDirectory directory)
    {
        foreach (var (nameOfLibrary, source) in fixture.Libraries ?? [])
        {
            Assert.Equal(Path.GetFileName(nameOfLibrary), nameOfLibrary);
            var library = Compilation.Create(SourceText.From(source));
            Assert.False(library.HasErrors, string.Join(Environment.NewLine, library.Diagnostics));
            File.WriteAllBytes(directory.PathOf(nameOfLibrary + ".xelib"),
                XelibWriter.Write(library, new XelibWriteOptions(nameOfLibrary)));
        }
        var sources = fixture.Files.ToDictionary(pair => pair.Key, pair => MarkedText.Parse(pair.Value));
        Assert.Contains(fixture.Entry, sources.Keys);
        foreach (var (file, marked) in sources)
        {
            Assert.False(Path.IsPathRooted(file) || file.Split('/', '\\').Contains(".."), file);
            directory.Write(file, marked.Source.Text);
        }
        return sources;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task MatchesReviewedSnapshot(string name)
    {
        var fixture = ReadFixture(name, out var fixtureBytes);
        var run = RunIdentity.Parse(Environment.GetEnvironmentVariable("XENON_FEATURE_RUN_ID"),
            Environment.GetEnvironmentVariable("XENON_FEATURE_INPUT_HASH"));
        var executed = new List<ExecutedQuery>();
        using var directory = new TestDirectory();
        var sources = WriteFixture(fixture, directory);
        var publications = Channel.CreateUnbounded<JsonElement>();
        await using var session = new LanguageServerSession((method, payload) =>
        {
            if (method == "textDocument/publishDiagnostics")
                publications.Writer.TryWrite(JsonSerializer.SerializeToElement(payload, Json));
            return Task.CompletedTask;
        }, diagnosticDebounce: TimeSpan.Zero);

        var entry = directory.PathOf(fixture.Entry);
        var capabilities = new { textDocument = LspTestProtocol.HierarchicalDocumentSymbols };
        var initParams = Path.GetExtension(entry) == ".xe"
            ? LspTestProtocol.Json(new { capabilities, rootUri = DocumentUri.FromPath(entry).AbsoluteUri })
            : LspTestProtocol.Json(new { capabilities, initializationOptions = new { workspacePath = entry } });
        var init = await session.HandleRequestAsync("initialize", initParams, default);
        var legend = JsonSerializer.SerializeToElement(init, Json).GetProperty("capabilities")
            .GetProperty("semanticTokensProvider").GetProperty("legend");
        await session.HandleNotificationAsync("initialized", LspTestProtocol.Json(new { }), default);
        var actual = new JsonObject();
        var versions = new Dictionary<string, int>();
        for (int index = 0; index < fixture.Steps.Length; index++)
        {
            var step = fixture.Steps[index];
            Assert.Contains(step.File, sources.Keys);
            string uri = DocumentUri.FromPath(directory.PathOf(step.File)).AbsoluteUri;
            var marked = step.Text is null ? sources[step.File] : MarkedText.Parse(step.Text);
            sources[step.File] = marked;
            int version = versions.GetValueOrDefault(step.File) + 1;
            versions[step.File] = version;
            if (version == 1)
                await session.HandleNotificationAsync("textDocument/didOpen", LspTestProtocol.Json(new
                    { textDocument = new { uri, version, text = marked.Source.Text } }), default);
            else
                await session.HandleNotificationAsync("textDocument/didChange", LspTestProtocol.Json(new
                    { textDocument = new { uri, version }, contentChanges = new[] { new { text = marked.Source.Text } } }), default);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            JsonElement publication;
            do { publication = await publications.Reader.ReadAsync(timeout.Token); }
            while (publication.GetProperty("uri").GetString() != uri || publication.GetProperty("version").GetInt32() != version);
            foreach (var query in step.Queries)
            {
                var position = query.At is null ? default : marked.Position(query.At);
                var parameters = LspTestProtocol.Json(new { textDocument = new { uri }, position,
                    newName = query.NewName, query = query.Search ?? "", context = new { includeDeclaration = true } });
                JsonElement result;
                if (query.Method is "compiler" or "inlayHints" or "directDocumentSymbols" or "directCompletion")
                {
                    var path = Path.GetFullPath(directory.PathOf(step.File));
                    var workspace = session.Workspaces.Select(workspace => workspace.CurrentSnapshot)
                        .First(snapshot => snapshot.Documents.Any(doc => doc.PhysicalPath == path));
                    var doc = workspace.Documents.First(doc => doc.PhysicalPath == path);
                    var project = workspace.GetProject(doc.ProjectId);
                    if (query.Method == "compiler")
                    {
                        var compilation = await project.GetCompilationAsync();
                        var model = await project.GetSemanticModelAsync(doc.Id);
                        var occurrence = query.At is null ? null :
                            model.GetEditorSymbolAtPosition(doc.SyntaxTree, marked.Offsets[query.At]);
                        int offset = query.At is null ? -1 : marked.Offsets[query.At];
                        var token = doc.SyntaxTree.Tokens.FirstOrDefault(t => t.Location.Span.Start <= offset && offset < t.Location.Span.End);
                        var enclosing = SyntaxNavigator.DescendantNodesAndSelf(doc.SyntaxTree.Root)
                            .Where(node => SyntaxNavigator.GetSpan(node) is var span && span.Start <= offset && offset < span.End)
                            .ToArray();
                        var nodes = enclosing.Select(node => node.Kind.ToString()).Distinct().ToArray();
                        var callee = query.CallSite ? FindCompilerCallee(enclosing, token, model) : null;
                        result = JsonSerializer.SerializeToElement(new
                        {
                            symbol = occurrence?.Symbol.ToDisplayString(SymbolDisplayFormat.Signature),
                            editorKind = occurrence is { } match ? EditorSymbolClassifier.GetKind(match.Symbol).ToString() : null,
                            tokenKind = token?.Kind.ToString(), spelling = token?.Text, tokenStart = token?.Location.Span.Start, nodes,
                            completionContext = query.CompletionContext ? new
                            {
                                offset, isSuppressed = doc.SyntaxTree.GetCompletionContext(offset).IsSuppressed,
                                visibleLocals = VisibleLocalsAtCaret(model, doc.SyntaxTree, offset)
                            } : null,
                            facts = query.CompilerFacts ? GetCompilerFacts(occurrence?.Symbol, enclosing, query.Documentation, model) : null,
                            initializer = query.Inference && enclosing.OfType<VariableDeclarationStatementSyntax>()
                                .LastOrDefault(declaration => declaration.IdentifierToken == token &&
                                    declaration.Type is InferredTypeSyntax)?.Initializer is { } expression
                                ? new { kind = expression.Kind.ToString(), text = marked.Source.GetText(SyntaxNavigator.GetSpan(expression)),
                                    symbol = model.GetSymbolInfo(expression).Symbol?.ToDisplayString(SymbolDisplayFormat.Signature) }
                                : null,
                            callArguments = callee?.Bounds, intrinsicForms = callee?.IntrinsicForms,
                            nestedArguments = NestedArgumentLists(doc.SyntaxTree.Root, callee?.Bounds, model),
                            receiverType = query.ReceiverType ? CompilerReceiverType(enclosing, token, model) : null,
                            trivia = query.Trivia is not null ? CompilerTrivia(doc.SyntaxTree, token, marked.Offsets[query.Trivia]) : null,
                            documentedSummary = query.Documentation ? occurrence?.Symbol.Documentation?.Summary : null,
                            diagnostics = compilation.Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal).ToArray(),
                        }, Json);
                    }
                    else if (query.Method == "directCompletion")
                    {
                        var services = new DocumentLanguageServices(workspace, doc.Id);
                        var candidates = await services.GetCompletionsAsync(marked.Offsets[query.At!]);
                        result = JsonSerializer.SerializeToElement(new { isIncomplete = false,
                            items = candidates.Select(item => new { label = item.Name,
                                kind = item.Kind?.ToString() ?? "Keyword", detail = item.Detail }) }, Json);
                    }
                    else if (query.Method == "directDocumentSymbols")
                    {
                        var services = new DocumentLanguageServices(workspace, doc.Id);
                        var outline = await services.GetDocumentSymbolsAsync();
                        result = JsonSerializer.SerializeToElement(outline.Select(item =>
                            LspCoreIntelligence.DocumentSymbol(item, doc.EffectiveText)), Json);
                    }
                    else
                    {
                        var services = new DocumentLanguageServices(workspace, doc.Id);
                        var span = query.At is null ? new TextSpan(0, doc.EffectiveText.Length) :
                            new TextSpan(marked.Offsets[query.At], 0);
                        var hints = await services.GetInlayHintsAsync(span);
                        result = JsonSerializer.SerializeToElement(hints, Json);
                    }
                }
                else if (query.ErrorCode is { } errorCode)
                {
                    var failure = await Assert.ThrowsAsync<JsonRpcException>(
                        () => session.HandleRequestAsync(query.Method, parameters, default));
                    Assert.Equal(errorCode, failure.Code);
                    result = JsonSerializer.SerializeToElement(new { error = failure.Code, message = failure.Message }, Json);
                }
                else if (query.Method == "diagnostics")
                    result = publication.GetProperty("diagnostics");
                else
                {
                    try
                    {
                        result = JsonSerializer.SerializeToElement(
                            await session.HandleRequestAsync(query.Method, parameters, default), Json);
                    }
                    catch (JsonRpcException error)
                    {
                        throw new InvalidOperationException($"{name}#{query.Id} ({query.Method}): {error.Message}", error);
                    }
                }
                if (query.Label is not null)
                {
                    Assert.Equal("textDocument/completion", query.Method);
                    var matches = result.GetProperty("items").EnumerateArray()
                        .Where(item => item.GetProperty("label").GetString() == query.Label).ToArray();
                    Assert.True(matches.Length > 0, $"{name}#{query.Id}: missing completion '{query.Label}'");
                    result = result.TryGetProperty("itemDefaults", out var defaults)
                        ? JsonSerializer.SerializeToElement(new { items = matches, itemDefaults = defaults }, Json)
                        : JsonSerializer.SerializeToElement(matches, Json);
                }
                if (query.Selection is not null)
                {
                    var selection = result.GetProperty("range").Deserialize<LspRange>(Json);
                    Assert.Equal(new LspRange(marked.Position(query.Selection + ".start"), marked.Position(query.Selection + ".end")), selection);
                }
                var snapshot = query.Method == "textDocument/semanticTokens/full" ? DecodeTokens(result, marked.Source, legend, position: query.At is null ? null : position) :
                    NormalizeResult(query.Method, result, directory.Path);
                actual.Add(query.Id, snapshot);
                if (run is not null) executed.Add(new ExecutedQuery(query.Id, query.Method, step.File, index));
            }
        }

        Assert.NotEmpty(actual);
        string resultText = actual.ToJsonString(Json).ReplaceLineEndings("\n");
        CheckOrCollectResult(Fixtures, name, resultText, Environment.GetEnvironmentVariable("XENON_FEATURE_RESULTS"),
            Environment.GetEnvironmentVariable("XENON_FEATURE_COLLECT_ONLY"),
            run?.Report(name, fixtureBytes, executed, resultText));
    }

    private sealed record ExecutedQuery(string Id, string Method, string File, int Step);

    private sealed record RunIdentity(string RunId, string InputHash)
    {
        public static RunIdentity? Parse(string? runId, string? inputHash)
        {
            if (runId is null && inputHash is null) return null;
            if (!Guid.TryParseExact(runId, "D", out var id) || id.ToString("D") != runId ||
                inputHash is null || !Regex.IsMatch(inputHash, @"\A[0-9a-f]{64}\z"))
                throw new InvalidOperationException("A collection run requires a UUID XENON_FEATURE_RUN_ID and SHA-256 XENON_FEATURE_INPUT_HASH.");
            return new RunIdentity(runId!, inputHash);
        }

        public string Report(string fixture, byte[] bytes, List<ExecutedQuery> queries, string observation, string layer = "managed") =>
            JsonSerializer.Serialize(new { RunId, InputHash, layer, fixture,
                fixtureHash = Convert.ToHexStringLower(SHA256.HashData(bytes)), queries, observation }, Json);
    }

    private static void CheckOrCollectResult(string fixtures, string name, string resultText, string? output, string? mode,
        string? executionReport = null)
    {
        if (mode == "1" && (string.IsNullOrWhiteSpace(output) || !Directory.Exists(output)))
            throw new InvalidOperationException("XENON_FEATURE_COLLECT_ONLY=1 requires an existing XENON_FEATURE_RESULTS directory.");
        if (!string.IsNullOrEmpty(output))
            File.WriteAllText(Path.Combine(output, name + ".json"), executionReport ?? resultText);
        if (mode == "1") return;
        string expectedPath = Path.Combine(fixtures, name + ".snapshot.json");
        string expected = File.Exists(expectedPath) ? File.ReadAllText(expectedPath).ReplaceLineEndings("\n").TrimEnd() : "";
        if (expected != resultText)
            File.WriteAllText(Path.Combine(fixtures, name + ".actual.json"), resultText + "\n");
        Assert.Equal(expected, resultText);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("true")]
    [InlineData("1")]
    public void CollectionSkipsSnapshotComparisonOnlyWhenExplicitlyRequested(string? mode)
    {
        using var directory = new TestDirectory();
        string snapshot = directory.Write("sample.snapshot.json", """{"symbol":"before"}""");
        string output = Directory.CreateDirectory(directory.PathOf("results")).FullName;
        const string observed = """{"symbol":"after"}""";
        void Run() => CheckOrCollectResult(directory.Path, "sample", observed, output, mode);
        if (mode == "1")
        {
            Run();
            Assert.False(File.Exists(directory.PathOf("sample.actual.json")));
        }
        else
        {
            Assert.Throws<Xunit.Sdk.EqualException>(Run);
            Assert.Equal(observed + "\n", File.ReadAllText(directory.PathOf("sample.actual.json")));
        }
        Assert.Equal(observed, File.ReadAllText(Path.Combine(output, "sample.json")));
        Assert.Equal("""{"symbol":"before"}""", File.ReadAllText(snapshot));
    }

    [Fact]
    public void CollectOnlyRequiresAnExistingOutputDirectory()
    {
        using var directory = new TestDirectory();
        foreach (string? output in new[] { null, " ", directory.PathOf("missing") })
        {
            var error = Assert.Throws<InvalidOperationException>(
                () => CheckOrCollectResult(directory.Path, "sample", "{}", output, "1"));
            Assert.Contains("XENON_FEATURE_RESULTS", error.Message);
        }
    }

    [Fact]
    public void ManagedExecutionReportIdentifiesActualInputAndExecutedRequests()
    {
        const string id = "f138888e-cd3a-448a-abbf-e5ec55887deb";
        string inputHash = new('a', 64);
        Assert.Null(RunIdentity.Parse(null, null));
        Assert.Throws<InvalidOperationException>(() => RunIdentity.Parse(id, null));
        Assert.Throws<InvalidOperationException>(() => RunIdentity.Parse(null, inputHash));
        Assert.Throws<InvalidOperationException>(() => RunIdentity.Parse(id, "invalid"));
        var run = Assert.IsType<RunIdentity>(RunIdentity.Parse(id, inputHash));
        const string observed = """{"resolve":null}""";
        var report = JsonDocument.Parse(run.Report("sample", "abc"u8.ToArray(),
            [new ExecutedQuery("resolve", "textDocument/definition", "lib.xe", 2)], observed));
        using (report)
        {
            var root = report.RootElement;
            Assert.Equal(id, root.GetProperty("runId").GetString());
            Assert.Equal(inputHash, root.GetProperty("inputHash").GetString());
            Assert.Equal("managed", root.GetProperty("layer").GetString());
            Assert.Equal("sample", root.GetProperty("fixture").GetString());
            Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", root.GetProperty("fixtureHash").GetString());
            var query = Assert.Single(root.GetProperty("queries").EnumerateArray());
            Assert.Equal("resolve", query.GetProperty("id").GetString());
            Assert.Equal("textDocument/definition", query.GetProperty("method").GetString());
            Assert.Equal("lib.xe", query.GetProperty("file").GetString());
            Assert.Equal(2, query.GetProperty("step").GetInt32());
            Assert.Equal(observed, root.GetProperty("observation").GetString());
        }
    }

    private static JsonArray DecodeTokens(JsonElement result, SourceText source, JsonElement legend, LspPosition? position)
    {
        string[] types = legend.GetProperty("tokenTypes").Deserialize<string[]>()!;
        string[] modifiers = legend.GetProperty("tokenModifiers").Deserialize<string[]>()!;
        int[] data = result.GetProperty("data").Deserialize<int[]>()!;
        Assert.Equal(0, data.Length % 5);
        var tokens = new JsonArray();
        int line = 0, character = 0;
        for (int i = 0; i < data.Length; i += 5)
        {
            line += data[i];
            character = (data[i] == 0 ? character : 0) + data[i + 1];
            int length = data[i + 2], bits = data[i + 4];
            Assert.InRange(character + length, character + 1, source.GetLineLength(line));
            Assert.Equal(0, bits >> modifiers.Length);
            if (position is { } at && (at.Line != line || at.Character < character || at.Character >= character + length)) continue;
            string text = source.Text.Substring(source.GetLineStart(line) + character, length);
            var flags = modifiers.Where((_, bit) => (bits & (1 << bit)) != 0);
            tokens.Add($"{line}:{character}-{character + length} {text} | {string.Join(" ", flags.Prepend(types[data[i + 3]]))}");
        }
        return tokens;
    }

    private static JsonNode? NormalizeResult(string method, JsonElement value, string root)
    {
        // Keep literal insertion text and protocol edit ranges intact. Position
        // strings used for navigation snapshots cannot be applied as text edits.
        if (method is "textDocument/completion" or "directCompletion") return CompletionJson(value);
        var normalized = Normalize(value, root);
        if (normalized is JsonArray array && method is "diagnostics" or "textDocument/references" or
            "textDocument/definition" or "textDocument/typeDefinition" or "textDocument/implementation")
            return new JsonArray(array.OrderBy(node => node?.ToJsonString(), StringComparer.Ordinal)
                .Select(node => node?.DeepClone()).ToArray());
        return normalized;
    }

    private static JsonNode? CompletionJson(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
            return new JsonArray(value.EnumerateArray().Select(CompletionJson).ToArray());
        if (value.ValueKind != JsonValueKind.Object) return JsonNode.Parse(value.GetRawText());
        var obj = new JsonObject();
        foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
            obj.Add(property.Name, CompletionJson(property.Value));
        return obj;
    }

    private static JsonNode? Normalize(JsonElement value, string root)
    {
        if (value.ValueKind == JsonValueKind.String)
            return JsonValue.Create(RelativeUri(value.GetString()!, root));
        if (value.ValueKind == JsonValueKind.Array)
            return new JsonArray(value.EnumerateArray().Select(item => Normalize(item, root)).ToArray());
        if (value.ValueKind != JsonValueKind.Object) return JsonNode.Parse(value.GetRawText());
        if (value.TryGetProperty("start", out var start) && start.ValueKind == JsonValueKind.Object &&
            value.TryGetProperty("end", out var end) && end.ValueKind == JsonValueKind.Object)
            return JsonValue.Create($"{Coordinate(start)}..{Coordinate(end)}");
        var obj = new JsonObject();
        foreach (var property in value.EnumerateObject().OrderBy(p => RelativeUri(p.Name, root), StringComparer.Ordinal))
            obj.Add(RelativeUri(property.Name, root), Normalize(property.Value, root));
        return obj;
    }

    private static string Coordinate(JsonElement pos) => $"{pos.GetProperty("line")}:{pos.GetProperty("character")}";

    private static string RelativeUri(string value, string root)
    {
        if (!value.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return value;
        string relative = Path.GetRelativePath(root, new Uri(value).LocalPath).Replace('\\', '/');
        Assert.False(relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative), value);
        return relative;
    }

    private sealed record Fixture(string Entry, Dictionary<string, string> Files, Step[] Steps,
        Dictionary<string, string>? Libraries = null);
    private sealed record Step(string File, string? Text, Query[] Queries);
    private sealed record Query(string Id, string Method, string? At, string? Selection, string? NewName, string? Search, string? Label, int? ErrorCode,
        string? WireMethod, bool Direct = false, bool CallSite = false, bool CompilerFacts = false, bool Inference = false,
        bool ReceiverType = false, string? Trivia = null, bool Documentation = false, bool CompletionContext = false);

    private sealed record MarkedText(SourceText Source, Dictionary<string, int> Offsets)
    {
        public LspPosition Position(string name) => LspTextCoordinates.ToPosition(Source, Offsets[name]);

        public static MarkedText Parse(string input)
        {
            var clean = new StringBuilder();
            var offsets = new Dictionary<string, int>(StringComparer.Ordinal);
            int previous = 0;
            foreach (Match marker in Regex.Matches(input, @"/\*@([\w.-]+)\*/"))
            {
                clean.Append(input, previous, marker.Index - previous);
                offsets.Add(marker.Groups[1].Value, clean.Length);
                previous = marker.Index + marker.Length;
            }
            clean.Append(input, previous, input.Length - previous);
            return new(SourceText.From(clean.ToString()), offsets);
        }
    }
}
