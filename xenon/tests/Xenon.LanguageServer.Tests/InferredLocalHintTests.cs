using System.Text.Json;
using Xenon.Compiler.Text;
using Xenon.LanguageServer.Protocol;
using Xenon.LanguageServer.Text;
using Xenon.ProjectSystem;
using Xenon.ProjectSystem.LanguageServices;

namespace Xenon.LanguageServer.Tests;

public sealed class InferredLocalHintTests
{
    [Theory]
    [InlineData("storage-operations", "hint-own", "Item*")]
    [InlineData("generic-callables", "hint-a", "Item")]
    [InlineData("generic-callables", "hint-c", "Item")]
    [InlineData("allocator-lifecycle", "hint-p", "Value*")]
    [InlineData("async-exceptions", "hint-count", "int")]
    [InlineData("async-exceptions", "hint-owner", "unique<Payload>")]
    public Task InferredLocalReportsItsBoundTypeAcrossServicesAndStdio(string fixtureName, string marker, string type) =>
        LanguageFixtureTests.CheckInferredLocal(fixtureName, marker, type);
}

public sealed partial class LanguageFixtureTests
{
    internal static async Task CheckInferredLocal(string fixtureName, string marker, string type)
    {
        var fixture = ReadFixture(fixtureName, out _);
        using var directory = new TestDirectory();
        var source = WriteFixture(fixture, directory)[fixture.Entry];
        string path = directory.PathOf(fixture.Entry);
        string uri = DocumentUri.FromPath(path).AbsoluteUri;
        using var workspace = Workspace.CreateOpenLooseDocument(path, source.Source.Text, new DocumentVersion(1));
        var snapshot = workspace.CurrentSnapshot;
        var services = new DocumentLanguageServices(snapshot, snapshot.Documents.Single().Id);
        int offset = source.Offsets[marker];
        var span = new TextSpan(offset, 1);
        var typed = Assert.Single(await services.GetInlayHintsAsync(span));
        Assert.Equal(new InlayHint(offset, type), typed);

        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri, capabilities = new { textDocument = new { inlayHint = new { } } } });
        await client.NotifyAsync("initialized", new { });
        var document = new { uri, languageId = "xenon", version = 1, text = source.Source.Text };
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = document });
        var response = await client.RequestAsync("textDocument/inlayHint",
            new { textDocument = new { uri }, range = LspTextCoordinates.ToRange(source.Source, span) });
        var hint = Assert.Single(response.GetProperty("result").EnumerateArray());
        Assert.Equal(source.Position(marker), hint.GetProperty("position").Deserialize<LspPosition>());
        Assert.Equal(": " + type, hint.GetProperty("label").GetString());
        Assert.Equal(1, hint.GetProperty("kind").GetInt32());
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
    }
}
