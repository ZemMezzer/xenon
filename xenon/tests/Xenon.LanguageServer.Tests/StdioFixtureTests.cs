using System.Text.Json;
using System.Text.Json.Nodes;
using Xenon.LanguageServer.Protocol;
using Xenon.LanguageServer.Text;

namespace Xenon.LanguageServer.Tests;

public sealed class StdioFixtureTests
{
    public static IEnumerable<object[]> Cases() => LanguageFixtureTests.WireCases();

    [Theory]
    [MemberData(nameof(Cases))]
    public Task RegisteredMethodsReturnReviewedWireResults(string name) => LanguageFixtureTests.RunWireFixture(name);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task DocumentSymbolNegotiatesTheRequestedShape(bool? hierarchical)
    {
        const string source = "namespace Shapes;\r\nstruct Box { /*🌒*/ public int Value; }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        object init = hierarchical.HasValue
            ? new { rootUri = uri, capabilities = new { textDocument = new { documentSymbol = new { hierarchicalDocumentSymbolSupport = hierarchical.Value } } } }
            : new { rootUri = uri };
        var capabilities = (await client.RequestAsync("initialize", init)).GetProperty("result").GetProperty("capabilities");
        Assert.True(capabilities.GetProperty("documentSymbolProvider").GetBoolean());
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = source } });
        var symbols = (await client.RequestAsync("textDocument/documentSymbol", new { textDocument = new { uri } }))
            .GetProperty("result");
        int column = source.Split('\n')[1].IndexOf("Value", StringComparison.Ordinal);
        var fieldRange = new LspRange(new LspPosition(1, column), new LspPosition(1, column + "Value".Length));
        if (hierarchical == true)
        {
            var ns = Assert.Single(symbols.EnumerateArray());
            Assert.Equal("Shapes", ns.GetProperty("name").GetString());
            var type = Assert.Single(ns.GetProperty("children").EnumerateArray());
            Assert.Equal("Box", type.GetProperty("name").GetString());
            var field = Assert.Single(type.GetProperty("children").EnumerateArray());
            Assert.Equal("Value", field.GetProperty("name").GetString());
            Assert.Equal(8, field.GetProperty("kind").GetInt32());
            Assert.Equal(fieldRange, field.GetProperty("selectionRange").Deserialize<LspRange>());
            Assert.False(field.TryGetProperty("location", out _));
        }
        else
        {
            var items = symbols.EnumerateArray().ToArray();
            Assert.Equal(new[] { "Shapes", "Box", "Value" }, items.Select(i => i.GetProperty("name").GetString()));
            Assert.All(items, item =>
            {
                Assert.Equal(uri, item.GetProperty("location").GetProperty("uri").GetString());
                Assert.False(item.TryGetProperty("children", out _));
                Assert.False(item.TryGetProperty("selectionRange", out _));
            });
            Assert.Equal("Shapes", items[1].GetProperty("containerName").GetString());
            Assert.Equal("Box", items[2].GetProperty("containerName").GetString());
            Assert.Equal(8, items[2].GetProperty("kind").GetInt32());
            Assert.Equal(fieldRange, items[2].GetProperty("location").GetProperty("range").Deserialize<LspRange>());
        }
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
    }

    [Fact]
    public void AnUnadvertisedMethodCannotPassEvenWhenItsResponseContainsTheExpectedSymbols()
    {
        using var directory = new TestDirectory();
        var location = new { uri = DocumentUri.FromPath(directory.PathOf("main.xe")).AbsoluteUri,
            range = new { start = new { line = 0, character = 7 }, end = new { line = 0, character = 12 } } };
        var response = JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id = 1,
            result = new[] { new { name = "Value", kind = 23, location } } });
        var supported = LanguageFixtureTests.WireObservation("workspace/symbol", response,
            JsonSerializer.SerializeToElement(new { workspaceSymbolProvider = true }), directory.Path);
        Assert.Equal("0:7..0:12", supported![0]!["location"]!["range"]!.GetValue<string>());
        var observation = LanguageFixtureTests.WireObservation("workspace/symbol", response,
            JsonSerializer.SerializeToElement(new { workspaceSymbolProvider = false }), directory.Path);
        Assert.Equal("Missing workspaceSymbolProvider", observation!["wireError"]!.GetValue<string>());
    }

    [Fact]
    public void AnInlayHintRequiresItsAdvertisedProviderAndRetainsTheProtocolPayload()
    {
        var response = JsonSerializer.SerializeToElement(new { jsonrpc = "2.0",
            result = new[] { new { position = new { line = 5, character = 14 }, kind = 1, label = ": Data" } } });
        var omitted = LanguageFixtureTests.WireObservation("textDocument/inlayHint", response, LspTestProtocol.Json(new { }), ".");
        Assert.Equal("Missing inlayHintProvider", (string?)omitted!["wireError"]);
        var configured = LspTestProtocol.Json(new { inlayHintProvider = new { resolveProvider = false } });
        var hints = LanguageFixtureTests.WireObservation("textDocument/inlayHint", response, configured, ".");
        var hint = Assert.Single(hints!.AsArray());
        Assert.Equal("5:14", (string?)hint!["position"]);
        Assert.Equal(": Data", (string?)hint["label"]);
        Assert.Equal(1, (int?)hint["kind"]);
    }

    [Fact]
    public void CompletionRequiresAdvertisedOptionsAndReturnsTheEntireList()
    {
        var response = LspTestProtocol.Json(new { jsonrpc = "2.0", result = new { isIncomplete = false,
            items = new[] { new { label = "answer", kind = 6 }, new { label = "namespace", kind = 14 } } } });
        foreach (var capabilities in new[] { LspTestProtocol.Json(new { }), LspTestProtocol.Json(new { completionProvider = true }) })
            Assert.Equal("Missing completionProvider", (string?)LanguageFixtureTests.WireObservation(
                "textDocument/completion", response, capabilities, ".")!["wireError"]);
        var supported = LspTestProtocol.Json(new { completionProvider = new { triggerCharacters = new[] { "." } } });
        var list = LanguageFixtureTests.WireObservation("textDocument/completion", response, supported, ".")!;
        Assert.False((bool)list["isIncomplete"]!);
        Assert.Equal(new[] { "answer", "namespace" }, list["items"]!.AsArray().Select(i => (string?)i!["label"]));
    }

    [Fact]
    public void CompletionObservationsPreserveEffectiveEditsAndLiteralText()
    {
        var range = new { start = new { line = 1, character = 2 }, end = new { line = 1, character = 4 } };
        const string text = "file:///tmp/keep-the-literal";
        var result = new { isIncomplete = false, itemDefaults = new { editRange = range },
            items = new[] { new { label = "Cell", filterText = "Ce", textEditText = text,
                textEdit = new { newText = text, insert = range, replace = range },
                additionalTextEdits = new[] { new { range, newText = text } } } } };
        var captured = LanguageFixtureTests.WireObservation("textDocument/completion",
            LspTestProtocol.Json(new { jsonrpc = "2.0", result }), LspTestProtocol.Json(new { completionProvider = new { } }), ".");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(JsonSerializer.Serialize(result)), captured));
    }
}

public sealed partial class LanguageFixtureTests
{
    private static readonly Dictionary<string, string> WireProviders = new()
    {
        ["textDocument/documentSymbol"] = "documentSymbolProvider",
        ["workspace/symbol"] = "workspaceSymbolProvider",
        ["textDocument/definition"] = "definitionProvider",
        ["textDocument/implementation"] = "implementationProvider",
        ["textDocument/inlayHint"] = "inlayHintProvider",
        ["textDocument/completion"] = "completionProvider",
        ["textDocument/hover"] = "hoverProvider",
        ["textDocument/typeDefinition"] = "typeDefinitionProvider",
        ["textDocument/references"] = "referencesProvider",
        ["textDocument/rename"] = "renameProvider",
        ["textDocument/prepareRename"] = "renameProvider",
        ["textDocument/signatureHelp"] = "signatureHelpProvider",
        ["textDocument/semanticTokens/full"] = "semanticTokensProvider",
        ["textDocument/publishDiagnostics"] = "textDocumentSync",
    };

    private static string WireMethod(Query query)
    {
        string method = query.Method switch
        {
            "inlayHints" => "textDocument/inlayHint",
            "diagnostics" => "textDocument/publishDiagnostics",
            _ => query.Method,
        };
        if (query.WireMethod is not null && query.WireMethod != method)
            throw new InvalidDataException($"Invalid stdio method binding for {query.Id}");
        return method;
    }

    internal static IEnumerable<object[]> WireCases() => Cases().Where(row =>
        ReadFixture((string)row[0], out _).Steps.SelectMany(s => s.Queries).Any(q => WireMethod(q) is { } method && WireProviders.ContainsKey(method)));

    internal static async Task RunWireFixture(string name)
    {
        var fixture = ReadFixture(name, out var bytes);
        string? output = Environment.GetEnvironmentVariable("XENON_WIRE_RESULTS");
        var run = RunIdentity.Parse(Environment.GetEnvironmentVariable("XENON_FEATURE_RUN_ID"),
            Environment.GetEnvironmentVariable("XENON_FEATURE_INPUT_HASH"));
        if (run is not null && !Directory.Exists(output))
            throw new InvalidOperationException("Wire collection requires an existing XENON_WIRE_RESULTS directory.");
        using var directory = new TestDirectory();
        var sources = WriteFixture(fixture, directory);
        string entry = directory.PathOf(fixture.Entry);
        var clientCaps = new
        {
            general = new { positionEncodings = new[] { "utf-16" } },
            textDocument = new
            {
                documentSymbol = new { hierarchicalDocumentSymbolSupport = true },
                inlayHint = new { dynamicRegistration = false },
                completion = new { dynamicRegistration = false },
            },
        };
        object init = Path.GetExtension(entry) == ".xe"
            ? new { capabilities = clientCaps, rootUri = DocumentUri.FromPath(entry).AbsoluteUri }
            : new { capabilities = clientCaps, initializationOptions = new { workspacePath = entry } };
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        var initialized = await client.RequestAsync("initialize", init);
        Assert.Equal("2.0", initialized.GetProperty("jsonrpc").GetString());
        var capabilities = initialized.GetProperty("result").GetProperty("capabilities");
        Assert.Equal("utf-16", capabilities.GetProperty("positionEncoding").GetString());
        await client.NotifyAsync("initialized", new { });
        var versions = new Dictionary<string, int>();
        var executed = new List<ExecutedQuery>();
        var actual = new JsonObject();
        var expected = run is null
            ? JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, name + ".snapshot.json")))!.AsObject()
            : null;
        for (int index = 0; index < fixture.Steps.Length; index++)
        {
            var step = fixture.Steps[index];
            string uri = DocumentUri.FromPath(directory.PathOf(step.File)).AbsoluteUri;
            var marked = sources[step.File] = step.Text is null ? sources[step.File] : MarkedText.Parse(step.Text);
            int version = versions[step.File] = versions.GetValueOrDefault(step.File) + 1;
            if (version == 1)
                await client.NotifyAsync("textDocument/didOpen", new
                    { textDocument = new { uri, languageId = "xenon", version, text = marked.Source.Text } });
            else
                await client.NotifyAsync("textDocument/didChange", new { textDocument = new { uri, version },
                    contentChanges = new[] { new { text = marked.Source.Text } } });
            var publication = await client.WaitForNotificationAsync("textDocument/publishDiagnostics", message =>
            {
                var parameters = message.GetProperty("params");
                return parameters.GetProperty("uri").GetString() == uri &&
                    parameters.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Number && v.GetInt32() == version;
            });
            foreach (var query in step.Queries)
            {
                if (WireMethod(query) is not { } method || !WireProviders.ContainsKey(method)) continue;
                var document = new { uri };
                var position = query.At is null ? new LspPosition(0, 0) : marked.Position(query.At);
                object parameters = method switch
                {
                    "workspace/symbol" => new { query = query.Search ?? "" },
                    "textDocument/documentSymbol" or "textDocument/semanticTokens/full" or "textDocument/publishDiagnostics" => new { textDocument = document },
                    "textDocument/references" => new { textDocument = document, position, context = new { includeDeclaration = true } },
                    "textDocument/rename" => new { textDocument = document, position, newName = query.NewName },
                    "textDocument/completion" => new { textDocument = document, position = marked.Position(query.At!),
                        context = new { triggerKind = 1 } },
                    "textDocument/inlayHint" => new { textDocument = document,
                        range = new LspRange(position, LspTextCoordinates.ToPosition(marked.Source, query.At is null
                            ? marked.Source.Length : Math.Min(marked.Source.Length, marked.Offsets[query.At] + 1))) },
                    _ => new { textDocument = document, position },
                };
                var response = method == "textDocument/publishDiagnostics" ? publication : await client.RequestAsync(method, parameters);
                var observation = method switch
                {
                    "textDocument/publishDiagnostics" => NormalizeResult("diagnostics", publication.GetProperty("params").GetProperty("diagnostics"), directory.Path),
                    "textDocument/semanticTokens/full" when response.TryGetProperty("result", out var tokenResult) &&
                        capabilities.TryGetProperty("semanticTokensProvider", out var provider) &&
                        provider.TryGetProperty("full", out var full) && full.ValueKind is JsonValueKind.True or JsonValueKind.Object =>
                        DecodeTokens(tokenResult, marked.Source, provider.GetProperty("legend"), null),
                    _ => WireObservation(method, response, capabilities, directory.Path),
                };
                actual.Add(query.Id, observation);
                executed.Add(new ExecutedQuery(query.Id, method, step.File, index));
                if (expected is not null)
                {
                    Assert.True(expected.ContainsKey(query.Id), $"{name}#{query.Id}: missing reviewed response");
                    var reviewed = expected[query.Id];
                    if (query.Method == "inlayHints")
                        reviewed = JsonSerializer.SerializeToNode(reviewed!.AsArray().Select(h =>
                        {
                            var point = LspTextCoordinates.ToPosition(marked.Source, (int)h!["position"]!);
                            return new { position = $"{point.Line}:{point.Character}", label = ": " + (string?)h["type"], kind = 1 };
                        }));
                    var snapshot = observation;
                    if (method == "textDocument/semanticTokens/full")
                        snapshot = DecodeTokens(response.GetProperty("result"), marked.Source,
                            capabilities.GetProperty("semanticTokensProvider").GetProperty("legend"), query.At is null ? null : position);
                    if (query.Label is not null)
                        snapshot = new JsonArray(observation!["items"]!.AsArray().Where(i => (string?)i!["label"] == query.Label)
                            .Select(i => i!.DeepClone()).ToArray());
                    if (query.ErrorCode is not null && observation?["wireError"] is JsonObject error)
                        snapshot = new JsonObject { ["error"] = error["code"]!.DeepClone(), ["message"] = error["message"]!.DeepClone() };
                    Assert.True(JsonNode.DeepEquals(reviewed, snapshot), $"{name}#{query.Id}: expected {reviewed}, received {snapshot}");
                }
            }
        }
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
        Assert.NotEmpty(actual);
        if (run is not null)
        {
            string report = run.Report(name, bytes, executed, actual.ToJsonString(Json), "lsp");
            File.WriteAllText(Path.Combine(output!, name + ".json"), report);
        }
    }

    internal static JsonNode? WireObservation(string method, JsonElement response, JsonElement capabilities, string root)
    {
        Assert.Equal("2.0", response.GetProperty("jsonrpc").GetString());
        if (!capabilities.TryGetProperty(WireProviders[method], out var provider) ||
            provider.ValueKind is not (JsonValueKind.True or JsonValueKind.Object) ||
            method == "textDocument/completion" && provider.ValueKind != JsonValueKind.Object ||
            method == "textDocument/prepareRename" && (provider.ValueKind != JsonValueKind.Object ||
                !provider.TryGetProperty("prepareProvider", out var prepare) || prepare.ValueKind != JsonValueKind.True))
            return new JsonObject { ["wireError"] = "Missing " + WireProviders[method] };
        if (response.TryGetProperty("error", out var error))
            return new JsonObject { ["wireError"] = Normalize(error, root) };
        var result = response.GetProperty("result");
        if (method == "textDocument/inlayHint" && result.ValueKind == JsonValueKind.Array)
            return new JsonArray(result.EnumerateArray().Select(h =>
            {
                var hint = Normalize(h, root)!.AsObject();
                hint["position"] = HintPosition(h.GetProperty("position"));
                return (JsonNode)hint;
            }).ToArray());
        return NormalizeResult(method, result, root);
    }

    private static string HintPosition(JsonElement position) =>
        $"{position.GetProperty("line").GetInt32()}:{position.GetProperty("character").GetInt32()}";
}
