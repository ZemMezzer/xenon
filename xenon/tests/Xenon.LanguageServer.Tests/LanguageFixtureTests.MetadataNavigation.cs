using System.Text.Json;
using Xenon.LanguageServer.Text;

namespace Xenon.LanguageServer.Tests;

public sealed partial class LanguageFixtureTests
{
    [Fact]
    public async Task MetadataContractNavigatesToConsumerImplementationAndSourceShadowOnStdio()
    {
        var fixture = ReadFixture("binary-library", out _);
        using var directory = new TestDirectory();
        var source = WriteFixture(fixture, directory)["main.xe"];
        string uri = DocumentUri.FromPath(directory.PathOf("main.xe")).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { initializationOptions = new { workspacePath = directory.PathOf(fixture.Entry) } });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = source.Source.Text } });
        async Task<JsonElement> Query(string method, string marker)
        {
            var response = await client.RequestAsync(method, new { textDocument = new { uri }, position = source.Position(marker) });
            return response.GetProperty("result");
        }
        var implementation = Assert.Single((await Query("textDocument/implementation", "slot")).EnumerateArray());
        Assert.Equal(uri, implementation.GetProperty("uri").GetString());
        Assert.Equal(source.Position("impl").Line, implementation.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
        Assert.Equal(source.Position("impl").Character, implementation.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
        Assert.Equal(JsonValueKind.Null, (await Query("textDocument/definition", "load")).ValueKind);
        var hover = (await Query("textDocument/hover", "load")).GetProperty("contents").GetProperty("value").GetString();
        source = MarkedText.Parse(fixture.Steps.Single(s => s.Queries.Any(q => q.Id == "shadow-definition")).Text!);
        await client.NotifyAsync("textDocument/didChange", new { textDocument = new { uri, version = 2 }, contentChanges = new[] { new { text = source.Source.Text } } });
        Assert.Equal(hover, (await Query("textDocument/hover", "load")).GetProperty("contents").GetProperty("value").GetString());
        var declaration = Assert.Single((await Query("textDocument/definition", "load")).EnumerateArray());
        Assert.Equal(uri, declaration.GetProperty("uri").GetString());
        var start = declaration.GetProperty("range").GetProperty("start");
        Assert.Equal(source.Position("source-load").Line, start.GetProperty("line").GetInt32());
        Assert.Equal(source.Position("source-load").Character, start.GetProperty("character").GetInt32());
    }

    [Fact]
    public async Task ContextuallyConvertedNullPointsToTheNominalPointeeOnStdio()
    {
        const string text = "struct Payload {} void Test() { Payload* value = null; int* primitive = null; }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", text)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text } });
        async Task<JsonElement> At(int character) => (await client.RequestAsync("textDocument/typeDefinition",
            new { textDocument = new { uri }, position = new { line = 0, character } })).GetProperty("result");
        var location = Assert.Single((await At(text.IndexOf("null", StringComparison.Ordinal))).EnumerateArray());
        Assert.Equal(uri, location.GetProperty("uri").GetString());
        var range = location.GetProperty("range");
        int name = text.IndexOf("Payload", StringComparison.Ordinal);
        Assert.Equal(name, range.GetProperty("start").GetProperty("character").GetInt32());
        Assert.Equal(name + "Payload".Length, range.GetProperty("end").GetProperty("character").GetInt32());
        Assert.Equal(JsonValueKind.Null, (await At(text.LastIndexOf("null", StringComparison.Ordinal))).ValueKind);
    }
}
