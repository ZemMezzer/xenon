using System.Text.Json;
using Xenon.Compiler.Text;
using Xenon.LanguageServer.Protocol;
using Xenon.LanguageServer.Text;
using Xenon.ProjectSystem;
using Xenon.ProjectSystem.LanguageServices;

namespace Xenon.LanguageServer.Tests;

public sealed class ProcessProtocolParityTests
{
    [Fact]
    public async Task ConstructorTargetsAndEditedArgumentsOfferDistinctCompletionsOnStdio()
    {
        const string prefix = "namespace Build; struct Parent { public Parent(int n) {} } " +
            "struct Item : Parent { public Item(int count) : ";
        const string initial = prefix + " {} }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", initial)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri, capabilities = new { } });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = initial } });
        var targets = await At(prefix.Length);
        Assert.All(targets, item => Assert.Equal(14, item.GetProperty("kind").GetInt32()));
        Assert.Equal(new[] { "base", "this" }, targets.Select(item => item.GetProperty("label").GetString()).Order().ToArray());
        const string edited = prefix + "base(count) {} }";
        await client.NotifyAsync("textDocument/didChange", new { textDocument = new { uri, version = 2 },
            contentChanges = new[] { new { text = edited } } });
        var arguments = await At(prefix.Length + "base(".Length);
        Assert.Contains(arguments, item => item.GetProperty("label").GetString() == "new" && item.GetProperty("kind").GetInt32() == 14);
        Assert.Contains(arguments, item => item.GetProperty("label").GetString() == "Item" && item.GetProperty("kind").GetInt32() == 22);
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());

        async Task<JsonElement[]> At(int character)
        {
            var reply = await client.RequestAsync("textDocument/completion", new { textDocument = new { uri }, position = new { line = 0, character } });
            var result = reply.GetProperty("result");
            Assert.False(result.GetProperty("isIncomplete").GetBoolean());
            return result.GetProperty("items").EnumerateArray().ToArray();
        }
    }

    [Fact]
    public async Task ReturnOperandAndEditedStatementOfferContextualCompletionsOnStdio()
    {
        const string source = "int Main() { var answer = 42; return answer; }";
        int offset = source.LastIndexOf("answer", StringComparison.Ordinal);
        using var directory = new TestDirectory();
        string path = directory.Write("main.xe", source);
        string uri = DocumentUri.FromPath(path).AbsoluteUri;
        using var workspace = Workspace.CreateOpenLooseDocument(path, source, new DocumentVersion(1));
        var snapshot = workspace.CurrentSnapshot;
        var services = new DocumentLanguageServices(snapshot, snapshot.Documents.Single().Id);
        var candidates = await services.GetCompletionsAsync(offset);
        Assert.Contains(candidates, item => item.Name == "answer" && item.Kind == Xenon.Compiler.Semantics.EditorSymbolKind.LocalVariable);
        Assert.Contains(candidates, item => item.Name == "new" && item.Kind is null);
        Assert.DoesNotContain(candidates, item => item.Name is "namespace" or "public" or "return");

        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = source } });
        var completion = await client.RequestAsync("textDocument/completion",
            new { textDocument = new { uri }, position = new { line = 0, character = offset } });
        var items = completion.GetProperty("result").GetProperty("items").EnumerateArray().ToArray();
        Assert.Contains(items, item => item.GetProperty("label").GetString() == "answer" && item.GetProperty("kind").GetInt32() == 6);
        Assert.Contains(items, item => item.GetProperty("label").GetString() == "new" && item.GetProperty("kind").GetInt32() == 14);
        Assert.DoesNotContain(items, item => item.GetProperty("label").GetString() is "namespace" or "public" or "return");

        const string edited = "int Main() { /*🌒*/ var answer = 42;  }";
        await client.NotifyAsync("textDocument/didChange", new { textDocument = new { uri, version = 2 },
            contentChanges = new[] { new { text = edited } } });
        int statement = edited.LastIndexOf("  }", StringComparison.Ordinal) + 1;
        var refreshed = await client.RequestAsync("textDocument/completion", new { textDocument = new { uri },
            position = new { line = 0, character = statement } });
        var next = refreshed.GetProperty("result").GetProperty("items").EnumerateArray().ToArray();
        Assert.Contains(next, item => item.GetProperty("label").GetString() == "return" && item.GetProperty("kind").GetInt32() == 14);
        Assert.DoesNotContain(next, item => item.GetProperty("label").GetString() is "namespace" or "public" or "await");
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
    }

    [Fact]
    public async Task CompletionAfterAnEditKeepsStaticAndInstanceMembersSeparate()
    {
        const string prefix = "namespace Shapes; struct Box { public int Value; public static int Count; private int hidden; } ";
        const string instance = prefix + "int Read(Box box) { return box.Value; }";
        const string type = prefix + "int Read(Box box) { return Box.Count; }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", instance)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = instance } });
        await Verify(instance, "box.", "Value", "Count");
        await client.NotifyAsync("textDocument/didChange", new { textDocument = new { uri, version = 2 },
            contentChanges = new[] { new { text = type } } });
        await Verify(type, "Box.", "Count", "Value");
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());

        async Task Verify(string text, string marker, string expected, string forbidden)
        {
            int column = text.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
            var response = await client.RequestAsync("textDocument/completion", new { textDocument = new { uri },
                position = new LspPosition(0, column), context = new { triggerKind = 2, triggerCharacter = "." } });
            var labels = response.GetProperty("result").GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("label").GetString()).ToArray();
            Assert.Contains(expected, labels);
            Assert.DoesNotContain(forbidden, labels);
            Assert.DoesNotContain("hidden", labels);
            Assert.DoesNotContain("namespace", labels);
        }
    }

    [Fact]
    public async Task InlayHintsMatchTypedServiceInUtf16RangesAndFollowTheOverlay()
    {
        const string disk = "int Main() { int answer = 42; return answer; }";
        const string line = "    /*🌒*/ var answer = 42; int known = 1; return answer;";
        const string source = "int Main() {\r\n" + line + "\r\n}";
        using var directory = new TestDirectory();
        string path = directory.Write("main.xe", disk);
        string uri = DocumentUri.FromPath(path).AbsoluteUri;
        using var workspace = Workspace.CreateOpenLooseDocument(path, source, new DocumentVersion(1));
        var snapshot = workspace.CurrentSnapshot;
        var services = new DocumentLanguageServices(snapshot, snapshot.Documents.Single().Id);
        var hint = Assert.Single(await services.GetInlayHintsAsync(new TextSpan(0, source.Length)));
        Assert.Equal(new InlayHint(source.IndexOf("answer", StringComparison.Ordinal) + "answer".Length, "int"), hint);

        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        var initialized = await client.RequestAsync("initialize", new
        {
            rootUri = uri, capabilities = new { textDocument = new { inlayHint = new { dynamicRegistration = false } } },
        });
        Assert.False(initialized.GetProperty("result").GetProperty("capabilities")
            .GetProperty("inlayHintProvider").GetProperty("resolveProvider").GetBoolean());
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = source } });
        Task<JsonElement> Hints(int row, int start, int end) => client.RequestAsync("textDocument/inlayHint",
            new { textDocument = new { uri }, range = new LspRange(new(row, start), new(row, end)) });
        var wire = Assert.Single((await Hints(1, 0, line.Length)).GetProperty("result").EnumerateArray());
        var position = LspTextCoordinates.ToPosition(services.Document.EffectiveText, hint.Position);
        Assert.Equal(position, wire.GetProperty("position").Deserialize<LspPosition>());
        Assert.Equal(": " + hint.Type, wire.GetProperty("label").GetString());
        Assert.Equal(1, wire.GetProperty("kind").GetInt32());
        Assert.Empty((await Hints(1, 0, position.Character)).GetProperty("result").EnumerateArray());
        Assert.Empty((await Hints(1, position.Character, position.Character)).GetProperty("result").EnumerateArray());
        var atStart = Assert.Single((await Hints(1, position.Character, position.Character + 1)).GetProperty("result").EnumerateArray());
        Assert.Equal(wire.GetRawText(), atStart.GetRawText());
        Assert.Empty((await Hints(1, position.Character + 1, line.Length)).GetProperty("result").EnumerateArray());
        Assert.Equal(LspErrorCodes.InvalidParams, (await Hints(1, 7, 2)).GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(LspErrorCodes.InvalidParams, (await Hints(1, 0, line.Length + 1)).GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(LspErrorCodes.MethodNotFound, (await client.RequestAsync("inlayHint/resolve", wire))
            .GetProperty("error").GetProperty("code").GetInt32());

        const string edited = "void Main() { var changed = true; }";
        await client.NotifyAsync("textDocument/didChange", new { textDocument = new { uri, version = 2 },
            contentChanges = new[] { new { text = edited } } });
        var changed = Assert.Single((await Hints(0, 0, edited.Length)).GetProperty("result").EnumerateArray());
        Assert.Equal(": bool", changed.GetProperty("label").GetString());
        Assert.Equal(new LspPosition(0, edited.IndexOf("changed", StringComparison.Ordinal) + "changed".Length),
            changed.GetProperty("position").Deserialize<LspPosition>());
        await client.NotifyAsync("textDocument/didClose", new { textDocument = new { uri } });
        Assert.Empty((await Hints(0, 0, disk.Length)).GetProperty("result").EnumerateArray());
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
    }

    [Fact]
    public async Task InlayHintsAreUnavailableWhenClientOmitsSupport()
    {
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", "void Run() { var x = 1; }")).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        var init = await client.RequestAsync("initialize", new { rootUri = uri, capabilities = new { textDocument = new { } } });
        Assert.False(init.GetProperty("result").GetProperty("capabilities").TryGetProperty("inlayHintProvider", out _));
        await client.NotifyAsync("initialized", new { });
        var response = await client.RequestAsync("textDocument/inlayHint", new { textDocument = new { uri },
            range = new LspRange(new(0, 0), new(0, 24)) });
        Assert.Equal(LspErrorCodes.MethodNotFound, response.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
    }

    [Fact]
    public async Task IntrinsicHoverAndSignatureHelpOnlyOfferBindableOperandForms()
    {
        const string source = """
            namespace Calls;
            void Bad() { free(1); delete(1); destruct(1); }
            void Raw(int* p) { free(p); }
            void Drop(int* p) { delete(p); }
            void RawArray(int[] a) { free(a); }
            void DropArray(int[] a) { delete(a); }
            void BadVoid(void* p) { delete(p); }
            """;
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = source } });
        var lines = source.Split('\n');
        await Check(1, "free", "T* pointer", "T[] pointer");
        await Check(1, "delete", "T* pointer", "T[] pointer");
        await Check(1, "destruct", "T value");
        await Check(2, "free", "int* pointer");
        await Check(3, "delete", "int* pointer");
        await Check(4, "free", "int[] pointer");
        await Check(5, "delete", "int[] pointer");
        await Check(6, "delete", "T* pointer", "T[] pointer");
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());

        async Task Check(int line, string operation, params string[] operands)
        {
            int column = lines[line].IndexOf(operation + "(", StringComparison.Ordinal);
            object At(int character) => new { textDocument = new { uri }, position = new { line, character } };
            var expected = operands.Select(operand => $"void {operation}({operand})").ToArray();
            var help = (await client.RequestAsync("textDocument/signatureHelp", At(column + operation.Length + 1))).GetProperty("result");
            Assert.Equal(expected, help.GetProperty("signatures").EnumerateArray().Select(item => item.GetProperty("label").GetString()));
            var hover = (await client.RequestAsync("textDocument/hover", At(column))).GetProperty("result");
            Assert.Equal("```xenon\n" + string.Join("\n", expected) + "\n```", hover.GetProperty("contents").GetProperty("value").GetString());
        }
    }

    [Fact]
    public async Task LooseFileWithoutNamespaceProducesUsableDocumentAndWorkspaceSymbols()
    {
        const string source = "int Main() { return 42; }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri, capabilities = new { textDocument = LspTestProtocol.HierarchicalDocumentSymbols } });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = source } });
        var outline = await client.RequestAsync("textDocument/documentSymbol", new { textDocument = new { uri } });
        var item = Assert.Single(outline.GetProperty("result").EnumerateArray());
        Assert.Equal("Main", item.GetProperty("name").GetString());
        Assert.Equal(4, item.GetProperty("selectionRange").GetProperty("start").GetProperty("character").GetInt32());
        var workspace = await client.RequestAsync("workspace/symbol", new { query = "" });
        var names = workspace.GetProperty("result").EnumerateArray().Select(symbol => symbol.GetProperty("name").GetString()).ToArray();
        Assert.Contains("Main", names);
        Assert.All(names, name => Assert.False(string.IsNullOrWhiteSpace(name)));
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
    }

    [Fact]
    public async Task WireResultsMatchLanguageServicesAcrossUtf16AndCrLf()
    {
        const string line = "int Read(Box item) { /*🌒*/ return item.Value; }";
        const string source = "namespace Wire;\r\nstruct Box { public int Value; }\r\n" + line;
        using var directory = new TestDirectory();
        string path = directory.Write("main.xe", source);
        string uri = DocumentUri.FromPath(path).AbsoluteUri;
        using var workspace = Workspace.CreateOpenLooseDocument(path, source, new DocumentVersion(1));
        var services = new DocumentLanguageServices(workspace.CurrentSnapshot, workspace.CurrentSnapshot.Documents.Single().Id);
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        JsonElement capabilities = (await client.RequestAsync("initialize", new
        {
            rootUri = uri,
            capabilities = new { general = new { positionEncodings = new[] { "utf-8", "utf-16" } },
                textDocument = LspTestProtocol.HierarchicalDocumentSymbols },
        })).GetProperty("result").GetProperty("capabilities");
        Assert.Equal("utf-16", capabilities.GetProperty("positionEncoding").GetString());
        Assert.True(capabilities.GetProperty("renameProvider").GetProperty("prepareProvider").GetBoolean());
        await client.NotifyAsync("initialized", new { });
        var document = new { uri };
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = source } });
        int column = line.IndexOf("Value", StringComparison.Ordinal);
        int offset = source.LastIndexOf("Value", StringComparison.Ordinal);
        var at = new { textDocument = document, position = new { line = 2, character = column } };
        var responses = await Task.WhenAll(client.RequestAsync("textDocument/hover", at),
            client.RequestAsync("textDocument/prepareRename", at), client.RequestAsync("textDocument/definition", at),
            client.RequestAsync("textDocument/semanticTokens/full", new { textDocument = document }),
            client.RequestAsync("textDocument/documentSymbol", new { textDocument = document }));
        var hover = Assert.IsType<HoverInfo>(await services.GetHoverAsync(offset));
        Assert.Contains(hover.Display, responses[0].GetProperty("result").GetProperty("contents").GetProperty("value").GetString());
        var rename = responses[1].GetProperty("result");
        Assert.Equal("Value", rename.GetProperty("placeholder").GetString());
        var range = rename.GetProperty("range");
        Assert.Equal(2, range.GetProperty("start").GetProperty("line").GetInt32());
        Assert.Equal(column, range.GetProperty("start").GetProperty("character").GetInt32());
        Assert.Equal(column + 5, range.GetProperty("end").GetProperty("character").GetInt32());
        var definition = Assert.Single((await services.GetDefinitionAsync(offset))!);
        var target = Assert.Single(responses[2].GetProperty("result").EnumerateArray());
        Assert.Equal(uri, target.GetProperty("uri").GetString());
        Assert.Equal(LspTextCoordinates.ToRange(services.Document.EffectiveText, definition.Span),
            target.GetProperty("range").Deserialize<LspRange>());

        var legend = capabilities.GetProperty("semanticTokensProvider").GetProperty("legend");
        string[] types = legend.GetProperty("tokenTypes").Deserialize<string[]>()!;
        var expected = await services.GetSemanticClassificationsAsync();
        var data = responses[3].GetProperty("result").GetProperty("data").Deserialize<int[]>()!;
        Assert.Equal(expected.Length * 5, data.Length);
        int tokenLine = 0, character = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            int index = i * 5;
            tokenLine += data[index];
            character = (data[index] == 0 ? character : 0) + data[index + 1];
            var token = expected[i];
            Assert.Equal(LspTextCoordinates.ToPosition(services.Document.EffectiveText, token.Span.Start), new LspPosition(tokenLine, character));
            Assert.Equal(token.Span.Length, data[index + 2]);
            Assert.Equal(JsonNamingPolicy.CamelCase.ConvertName(token.Kind.ToString()), types[data[index + 3]]);
            Assert.Equal((int)token.Modifiers, data[index + 4]);
        }
        Assert.Equal("Wire", Assert.Single(responses[4].GetProperty("result").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
    }

    [Fact]
    public async Task InvalidUrisAndMalformedIncrementalBatchLeaveTheServerUsable()
    {
        const string source = "namespace Batch; /*🌒*/ int Before() { return 1; }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = source } });
        foreach (string badUri in new[] { "relative", "https://invalid.test/source.xe" })
        {
            var response = await client.RequestAsync("textDocument/definition", new { textDocument = new { uri = badUri },
                position = new { line = 0, character = 0 } });
            Assert.Equal(LspErrorCodes.InvalidParams, response.GetProperty("error").GetProperty("code").GetInt32());
        }
        static object Range(int column, int length) => new { start = new { line = 0, character = column },
            end = new { line = 0, character = column + length } };
        int originalColumn = source.IndexOf("Before", StringComparison.Ordinal);
        // Replacing a surrogate pair by one character moves the second edit one UTF-16 unit left.
        var first = new { range = Range(source.IndexOf("🌒", StringComparison.Ordinal), 2), rangeLength = 2, text = "x" };
        var secondRange = Range(originalColumn - 1, 6);
        async Task Change(object length) => await client.NotifyAsync("textDocument/didChange", new
        {
            textDocument = new { uri, version = 2 }, contentChanges = new object[] { first, new { range = secondRange, rangeLength = length, text = "After" } },
        });
        async Task<JsonElement> Symbol(string query) => (await client.RequestAsync("workspace/symbol", new { query })).GetProperty("result");
        await Change("6");
        var before = Assert.Single((await Symbol("Before")).EnumerateArray());
        Assert.Equal(originalColumn, before.GetProperty("location").GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
        await Change(6);
        Assert.Empty((await Symbol("Before")).EnumerateArray());
        var after = Assert.Single((await Symbol("After")).EnumerateArray());
        Assert.Equal(originalColumn - 1, after.GetProperty("location").GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
        var (exit, error) = await client.ShutdownAsync();
        Assert.Equal(0, exit);
        string entry = Assert.Single(error.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("textDocument/didChange", entry);
        Assert.Contains("rangeLength", entry);
    }

    [Fact]
    public async Task RestartDiscardsOverlaysAfterRepeatedOpenEditAndClose()
    {
        using var directory = new TestDirectory();
        const string disk = "namespace Cycle; int OnDisk() { return 1; }";
        const string overlay = "namespace Cycle; int InOverlay() { return 2; }";
        string uri = DocumentUri.FromPath(directory.Write("main.xe", disk)).AbsoluteUri;
        var document = new { uri };
        for (int run = 0; run < 2; run++)
        {
            await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
            var init = new { rootUri = uri };
            Assert.True((await client.RequestAsync("initialize", init)).TryGetProperty("result", out _));
            await client.NotifyAsync("initialized", new { });
            Assert.Equal(LspErrorCodes.InvalidRequest, (await client.RequestAsync("initialize", init))
                .GetProperty("error").GetProperty("code").GetInt32());
            async Task<string[]> Names() => (await client.RequestAsync("workspace/symbol", new { query = "" }))
                .GetProperty("result").EnumerateArray().Select(item => item.GetProperty("name").GetString()!).ToArray();
            Assert.Contains("OnDisk", await Names());
            Assert.DoesNotContain("InOverlay", await Names());
            for (int cycle = 0; cycle < 6; cycle++)
            {
                int version = cycle * 3 + 1;
                await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version, text = "" } });
                await client.NotifyAsync("textDocument/didChange", new { textDocument = new { uri, version = version + 1 },
                    contentChanges = new[] { new { text = "namespace Cycle; int Broken( {" } } });
                var errors = await client.WaitForNotificationAsync("textDocument/publishDiagnostics", m =>
                    m.GetProperty("params").GetProperty("uri").GetString() == uri &&
                    m.GetProperty("params").TryGetProperty("version", out var published) &&
                    published.ValueKind == JsonValueKind.Number && published.GetInt32() == version + 1);
                Assert.NotEmpty(errors.GetProperty("params").GetProperty("diagnostics").EnumerateArray());
                await client.NotifyAsync("textDocument/didChange", new { textDocument = new { uri, version = version + 2 },
                    contentChanges = new[] { new { text = overlay } } });
                var symbols = await Names();
                Assert.Contains("InOverlay", symbols);
                Assert.DoesNotContain("OnDisk", symbols);
                var invalid = await client.RequestAsync("textDocument/hover", new { textDocument = document, position = new { line = "bad", character = 0 } });
                Assert.Equal(LspErrorCodes.InvalidParams, invalid.GetProperty("error").GetProperty("code").GetInt32());
                if (cycle == 0)
                {
                    foreach (var (method, context) in new (string, object)[]
                    {
                        ("textDocument/references", new { includeDeclaration = 1 }),
                        ("textDocument/completion", new { triggerKind = "2" }),
                    })
                    {
                        var malformed = await client.RequestAsync(method, new { textDocument = document, position = new { line = 0, character = 0 }, context });
                        Assert.Equal(LspErrorCodes.InvalidParams, malformed.GetProperty("error").GetProperty("code").GetInt32());
                    }
                }
                if (cycle == 5) break;
                await client.NotifyAsync("textDocument/didClose", new { textDocument = document });
                Assert.Contains("OnDisk", await Names());
            }
            Assert.Equal((0, string.Empty), await client.ShutdownAsync());
        }
    }
}
