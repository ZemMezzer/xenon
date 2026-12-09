using System.Text.Json;
using Xenon.LanguageServer.Protocol;
using Xenon.LanguageServer.Text;

namespace Xenon.LanguageServer.Tests;

public sealed partial class LanguageFixtureTests
{
    [Fact]
    public async Task StdioSuppressesExcludedCaretsAndRestoresCandidatesAfterUnicodeEdits()
    {
        const string header = "namespace Tools;\r\nstruct Cell { public int Value; }\r\nint Read(Cell cell, int counter) {\r\n";
        string marked = header + """
                /*@before-comment*//*/*@no-block-open*/ first
                🌒 /*@no-block*/ end */ /*@after-comment*/counter;
                // 🌒 co/*@no-line*/unter/*@no-line-end*/
                /// doc/*@no-doc*/umentation
                var s = /*@before-string*/"🌒co/*@no-string*/unter\/*@no-string-escape*/"x/*@no-before-quote*/"/*@after-string*/;
                var c = '\/*@no-char-escape*/n/*@no-char*/'/*@after-char*/;
                var n = 12/*@no-number*/34;
                if (n </*@no-operator*/= 3) {}
                #i/*@no-directive*/f OFF
                cell./*@no-inactive-member*/Value;
                #else
                cell./*@member*/Value;
                #endif
                delete(new Tools./*@qualified*/Cell());
                /*@statement*/return /*@expression*/counter;
            }
            """.ReplaceLineEndings("\r\n");
        var initial = MarkedText.Parse(marked);
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", initial.Source.Text)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await using var session = new LanguageServerSession((_, _) => Task.CompletedTask, diagnosticDebounce: TimeSpan.Zero);
        var initialize = new { rootUri = uri, capabilities = new { general = new { positionEncodings = new[] { "utf-16" } } } };
        var initialized = await client.RequestAsync("initialize", initialize);
        Assert.Equal("utf-16", initialized.GetProperty("result").GetProperty("capabilities").GetProperty("positionEncoding").GetString());
        await session.HandleRequestAsync("initialize", LspTestProtocol.Json(initialize), default);
        await Notify("initialized", new { });
        await Notify("textDocument/didOpen", new { textDocument = new { uri, version = 1, languageId = "xenon", text = initial.Source.Text } });
        await Published(1);
        var expected = new Dictionary<string, string>
        {
            ["before-comment"] = "counter", ["after-comment"] = "counter", ["before-string"] = "counter",
            ["after-string"] = "counter", ["after-char"] = "counter", ["statement"] = "return",
            ["member"] = "Value", ["qualified"] = "Cell", ["expression"] = "counter",
        };
        foreach (string marker in initial.Offsets.Keys)
            await Check(initial, marker, marker.StartsWith("no-", StringComparison.Ordinal) ? null : expected[marker]);

        int version = 1;
        foreach (string end in new[] { "// 🌒/*@eof*/", "/* 🌒/*@eof*/", "var s = \"🌒\\/*@eof*/",
            "var c = '\\/*@eof*/", "#if OFF\r\n/*@eof*/" })
        {
            var incomplete = MarkedText.Parse(header + end);
            await Notify("textDocument/didChange", new { textDocument = new { uri, version = ++version },
                contentChanges = new[] { new { text = incomplete.Source.Text } } });
            await Published(version);
            await Check(incomplete, "eof", null);
        }

        var editable = MarkedText.Parse(header + "    /*🌒*/ /*@edit*/return /*@target*/counter;\r\n}");
        await Notify("textDocument/didChange", new { textDocument = new { uri, version = ++version },
            contentChanges = new[] { new { text = editable.Source.Text } } });
        await Published(version);
        await Check(editable, "target", "counter");
        var open = editable.Position("edit");
        await Edit(new LspRange(open, open), "/*");
        var commented = MarkedText.Parse(header + "    /*🌒*/ /*return /*@target*/counter;\r\n}");
        await Check(commented, "target", null);
        await Edit(new LspRange(open, new LspPosition(open.Line, open.Character + 2)), "");
        await Check(editable, "target", "counter");
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());

        async Task Check(MarkedText text, string marker, string? label)
        {
            var request = new { textDocument = new { uri }, position = text.Position(marker), context = new { triggerKind = 1 } };
            const string method = "textDocument/completion";
            var wire = await client.RequestAsync(method, request);
            var inProcess = await session.HandleRequestAsync(method, LspTestProtocol.Json(request), default);
            foreach (var result in new[] { wire.GetProperty("result"), JsonSerializer.SerializeToElement(inProcess, Json) })
            {
                Assert.False(result.GetProperty("isIncomplete").GetBoolean());
                string?[] labels = result.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("label").GetString()).ToArray();
                if (label is null) Assert.True(labels.Length == 0, $"{marker} returned {string.Join(", ", labels)}");
                else Assert.Contains(label, labels);
            }
        }

        async Task Edit(LspRange range, string text)
        {
            await Notify("textDocument/didChange", new { textDocument = new { uri, version = ++version },
                contentChanges = new[] { new { range, text } } });
            await Published(version);
        }

        async Task Notify(string method, object parameters)
        {
            await session.HandleNotificationAsync(method, LspTestProtocol.Json(parameters), default);
            await client.NotifyAsync(method, parameters);
        }

        Task<JsonElement> Published(int v) => client.WaitForNotificationAsync("textDocument/publishDiagnostics", m =>
            m.GetProperty("params").GetProperty("uri").GetString() == uri &&
            m.GetProperty("params").GetProperty("version").GetInt32() == v);
    }
}
