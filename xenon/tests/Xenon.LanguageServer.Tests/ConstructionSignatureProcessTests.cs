using System.Text.Json;
using Xenon.LanguageServer.Text;

namespace Xenon.LanguageServer.Tests;

public sealed class ConstructionSignatureProcessTests
{
    [Fact]
    public async Task InaccessibleProtectedFieldIsReportedAtTheMemberName()
    {
        const string source = "namespace Access; struct Base { protected int Hidden; } int Bad(Base v) { return v.Hidden; }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, languageId = "xenon", version = 1, text = source } });
        var notification = await client.WaitForNotificationAsync("textDocument/publishDiagnostics",
            message => message.GetProperty("params").GetProperty("version").GetInt32() == 1);
        var error = Assert.Single(notification.GetProperty("params").GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("code").GetString() == "XE2004");
        Assert.Equal("XE2004", error.GetProperty("code").GetString());
        Assert.Equal("field 'Hidden' is protected in struct 'Base'", error.GetProperty("message").GetString());
        Assert.Equal(source.LastIndexOf("Hidden", StringComparison.Ordinal),
            error.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
    }

    [Fact]
    public async Task TypeDefinitionOfAnInvokedFunctionFieldTargetsItsReturnedType()
    {
        const string source = "struct Item {} struct Box { public function Item(int) Factory; } " +
            "Item Make(Box box) { return box.Factory(1); }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, languageId = "xenon", version = 1, text = source } });
        var reply = await client.RequestAsync("textDocument/typeDefinition", new { textDocument = new { uri },
            position = new { line = 0, character = source.LastIndexOf("Factory", StringComparison.Ordinal) } });
        var target = Assert.Single(reply.GetProperty("result").EnumerateArray());
        Assert.Equal(uri, target.GetProperty("uri").GetString());
        Assert.Equal(7, target.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
        Assert.Equal(11, target.GetProperty("range").GetProperty("end").GetProperty("character").GetInt32());
    }

    [Fact]
    public async Task ProviderArgumentsFieldSlotsAndConversionsSelectTheirOwnSignatures()
    {
        const string source = "allocator Heap { +Heap(nuint size, nuint alignment) { return malloc(size, alignment); } " +
            "-Heap(void* block) { free(block); } } allocator Derived : Heap {} " +
            "struct Box { public @Box(Heap* heap) {} public @Box(Derived* pool) {} public Box(int n) {} } " +
            "struct Pair { public bool Ready; public int Count; public Pair(int input) {} " +
            "public static int operator explicit(readonly Pair& pair) { return pair.Count; } } " +
            "struct Optional { public int First; private int Hidden = 2; } " +
            "void Run(Heap* h, Derived* d) { var a = new(h) Box(1); var b = new(d) Box(2); var limited = Optional { 1 }; " +
            "var p = Pair { true, 3 }; var converted = cast<int>(p); var builtin = cast<int>(3); delete(a); delete(b); }";
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await client.RequestAsync("initialize", new { rootUri = uri });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, languageId = "xenon", version = 1, text = source } });
        async Task<JsonElement> At(string fragment, int index)
        {
            int offset = source.IndexOf(fragment, StringComparison.Ordinal);
            Assert.True(offset >= 0);
            var response = await client.RequestAsync("textDocument/signatureHelp",
                new { textDocument = new { uri }, position = new { line = 0, character = offset + index } });
            return response.GetProperty("result");
        }
        foreach (var (fragment, cursor, expected, argument) in new[] {
            ("new(h)", 4, "@Box(Heap* heap)", 0), ("new(d)", 4, "@Box(Derived* pool)", 0),
            ("Box(2)", 4, "Box(int n)", 0), ("Pair { true", 7, "Pair { bool Ready, int Count }", 0),
            ("true, 3", 6, "Pair { bool Ready, int Count }", 1), ("Optional { 1", 11, "Optional { int First }", 0),
            ("cast<int>(p)", 10, "int operator explicit(readonly Pair& pair)", 0) })
        {
            var result = await At(fragment, cursor);
            Assert.True(result.ValueKind == JsonValueKind.Object, fragment + ": " + result);
            var selected = result.GetProperty("signatures")[result.GetProperty("activeSignature").GetInt32()];
            Assert.Equal(expected, selected.GetProperty("label").GetString());
            Assert.Equal(argument, result.GetProperty("activeParameter").GetInt32());
        }
        Assert.Equal(JsonValueKind.Null, (await At("cast<int>(3)", 10)).ValueKind);
    }
}
