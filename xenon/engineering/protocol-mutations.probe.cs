using System.Text.Json;
using Xenon.LanguageServer.Protocol;
using Xenon.LanguageServer.Text;

namespace Xenon.LanguageServer.Tests;

// Compiled only in the mutation runner's temporary copy of the test project.
public sealed class ProtocolMutationProbe
{
    [Fact]
    public Task CompareReviewedWireHints() => LanguageFixtureTests.RunWireFixture("bindings-and-scope");

    [Fact]
    public async Task CollectRegisteredHint()
    {
        const string fixture = "bindings-and-scope";
        await new LanguageFixtureTests().MatchesReviewedSnapshot(fixture);
        await LanguageFixtureTests.RunWireFixture(fixture);
    }

    [Fact]
    public async Task CollectOverlayVersions()
    {
        const string before = "void Run() { var answer = 1234; }";
        const string after = "void Run() { var answer = true; }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", before)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        var init = await client.RequestAsync("initialize", new { rootUri = uri,
            capabilities = new { textDocument = new { inlayHint = new { } } } });
        Assert.True(init.GetProperty("result").GetProperty("capabilities").TryGetProperty("inlayHintProvider", out _));
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, text = before } });
        int end = before.IndexOf("answer", StringComparison.Ordinal) + "answer".Length;
        Task<JsonElement> Query() => client.RequestAsync("textDocument/inlayHint", new { textDocument = new { uri },
            range = new LspRange(new(0, end), new(0, end + 1)) });
        var version1 = await Query();
        await client.NotifyAsync("textDocument/didChange", new { textDocument = new { uri, version = 2 },
            contentChanges = new[] { new { text = after } } });
        var version2 = await Query();
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
        string result = Environment.GetEnvironmentVariable("XENON_OVERLAY_OBSERVATION")
            ?? throw new InvalidOperationException("The mutation runner must supply a fresh observation path.");
        using var output = new FileStream(result, FileMode.CreateNew);
        JsonSerializer.Serialize(output, new { before, after, end, version1, version2 });
    }
}
