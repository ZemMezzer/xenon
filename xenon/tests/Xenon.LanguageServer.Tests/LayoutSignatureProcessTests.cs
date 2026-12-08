using System.Text.Json;
using Xenon.LanguageServer.Text;

namespace Xenon.LanguageServer.Tests;

public sealed class LayoutSignatureProcessTests
{
    [Fact]
    public async Task SizeAlignmentAndFieldOffsetExposeTheirOwnArgumentPositionsOnStdio()
    {
        const string source = "struct Item { public int Value; } nuint Twice(nuint a, nuint b) { return a + b; } " +
            "nuint Size() { return Twice(sizeof(Item), alignof(Item)) + offsetof(Item, Value); }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, languageId = "xenon", version = 1, text = source } });
        async Task<JsonElement> At(string prefix)
        {
            int start = source.LastIndexOf(prefix, StringComparison.Ordinal);
            Assert.True(start >= 0);
            var response = await client.RequestAsync("textDocument/signatureHelp",
                new { textDocument = new { uri }, position = new { line = 0, character = start + prefix.Length } });
            return response.GetProperty("result");
        }
        foreach (var (prefix, label, argument, parameters) in new[]
        {
            ("sizeof(", "nuint sizeof(type)", 0, new[] { "type" }),
            ("alignof(", "nuint alignof(type)", 0, new[] { "type" }),
            ("offsetof(", "nuint offsetof(type, field)", 0, new[] { "type", "field" }),
            ("offsetof(Item, ", "nuint offsetof(type, field)", 1, new[] { "type", "field" }),
        })
        {
            var result = await At(prefix);
            Assert.Equal(argument, result.GetProperty("activeParameter").GetInt32());
            var selected = result.GetProperty("signatures")[result.GetProperty("activeSignature").GetInt32()];
            Assert.Equal(label, selected.GetProperty("label").GetString());
            Assert.Equal(parameters, selected.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("label").GetString()));
        }
        Assert.Equal("nuint Twice(nuint a, nuint b)", (await At("Twice(sizeof(Item), ")).GetProperty("signatures")[0].GetProperty("label").GetString());
        Assert.Equal(JsonValueKind.Null, (await At("offsetof(Item, Value)")).ValueKind);
    }
}
