using System.Text.Json;
using System.Text.Json.Nodes;
using Xenon.Compiler;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;
using Xenon.LanguageServer.Protocol;
using Xenon.LanguageServer.Text;
using Xenon.ProjectSystem;

namespace Xenon.LanguageServer.Tests;

public sealed class CompletionApplicationTests
{
    // {|...$$...|} marks the expected client replacement and the request caret.
    // Definitions are independent markers in the text the compiler will actually receive.
    private sealed record Example(string Marked, string Label, SyntaxKind Node);
    private static Example GetExample(string scenario) => scenario switch
    {
        "identifier" => new("int Read(int /*@def*/value) { return {|$$|}; }", "value", SyntaxKind.NameExpression),
        "partial" => new("int Read() { int /*@def*/number = 4; /*🌒*/ return {|nu$$m|}; }\r\nint unfinished(",
            "number", SyntaxKind.NameExpression),
        "astral-prefix" => new("int Read(int /*@def*/𐐀counter) { return {|𐐀co$$|}; }", "𐐀counter", SyntaxKind.NameExpression),
        "astral-suffix" => new("int Read(int /*@def*/𐐀counter) { return {|𐐀co$$𐐁|}; }", "𐐀counter", SyntaxKind.NameExpression),
        "member" => new("struct Cell { public int /*@def*/Count; } int Read(Cell a) { return a.{|Co$$|}; }",
            "Count", SyntaxKind.MemberAccessExpression),
        "qualified" => new("namespace Lib.Shapes; public struct /*@def*/Box {} void Use() { delete(new Lib.Shapes.{|Bo$$|}()); }",
            "Box", SyntaxKind.NamedType),
        "extension" => new("interface View { int Get(); } int /*@def*/Choose(this View& self, int n) { return self.Get() + n; } " +
            "int Read(View& value) { return value.{|Ch$$|}(2); }", "Choose", SyntaxKind.MemberAccessExpression),
        "generic" => new("struct /*@def*/Box<T> { public T item; } void Use({|Bo$$|}<int> value) {}",
            "Box", SyntaxKind.NamedType),
        "constructor" => new("struct Parent { public Parent(int n) {} } struct Child : Parent { public Child(int n) : {|$$|}(n) {} }",
            "base", SyntaxKind.ConstructorDeclaration),
        "allocator" => new("allocator Heap { +Heap(nuint n, nuint a) { return malloc(n, a); } -Heap(void* p) { free(p); } } " +
            "void Use(Heap* /*@def*/provider) { int[] values = new({|pro$$|}) int[4]; delete(values); }",
            "provider", SyntaxKind.NewExpression),
        "ownership" => new("struct Item { public int n; } Item Take(Item input) { return {|mo$$|} input; }",
            "move", SyntaxKind.MoveExpression),
        "keyword" => new("int Answer() { {|ret$$|} 42; }", "return", SyntaxKind.ReturnStatement),
        _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
    };

    [Theory]
    [InlineData("identifier")]
    [InlineData("partial")]
    [InlineData("astral-prefix")]
    [InlineData("astral-suffix")]
    [InlineData("member")]
    [InlineData("qualified")]
    [InlineData("extension")]
    [InlineData("generic")]
    [InlineData("constructor")]
    [InlineData("allocator")]
    [InlineData("ownership")]
    [InlineData("keyword")]
    public async Task AcceptedWireItemChangesOnlyTheExpectedTextAndBindsInContext(string scenario)
    {
        var example = GetExample(scenario);
        if (!example.Marked.StartsWith("namespace ", StringComparison.Ordinal))
            example = example with { Marked = "namespace Application; " + example.Marked };
        var marked = example.Marked.Replace("/*@def*/", "", StringComparison.Ordinal);
        int start = marked.IndexOf("{|", StringComparison.Ordinal);
        int cursor = marked.IndexOf("$$", StringComparison.Ordinal) - 2;
        int end = marked.IndexOf("|}", StringComparison.Ordinal) - 4;
        string original = marked.Replace("{|", "").Replace("$$", "").Replace("|}", "");
        string expected = original[..start] + example.Label + original[end..];
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", original)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await OpenAsync(client, uri, original);
        var item = await CompletionAsync(client, uri, original, cursor, example.Label);
        var applied = ApplyClientReplace(original, cursor, item);
        Assert.Equal((start, end, expected), applied);
        var diagnostics = await ChangeAsync(client, uri, 2, applied.Text);
        var tree = SyntaxTree.Parse(SourceText.From(applied.Text));
        var compilation = Compilation.Create([tree]);
        if (scenario == "partial")
        {
            int unfinished = applied.Text.IndexOf("int unfinished", StringComparison.Ordinal);
            Assert.NotEmpty(compilation.Diagnostics);
            Assert.All(compilation.Diagnostics, d => Assert.True(d.Location.Span.Start >= unfinished, d.ToString()));
            Assert.All(diagnostics.EnumerateArray(), d => Assert.Equal(1, d.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32()));
        }
        else
        {
            Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics));
            Assert.DoesNotContain(diagnostics.EnumerateArray(), d => d.GetProperty("severity").GetInt32() == 1);
        }
        var token = Assert.Single(tree.Tokens, t => t.Location.Span.Start == start && t.Text == example.Label);
        var enclosing = SyntaxNavigator.DescendantNodesAndSelf(tree.Root).Where(n =>
            SyntaxNavigator.GetSpan(n) is var span && span.Start <= start && start < span.End).ToArray();
        Assert.Contains(enclosing, n => n.Kind == example.Node);
        switch (scenario)
        {
            case "constructor":
                Assert.Equal(token, Assert.Single(enclosing.OfType<ConstructorDeclarationSyntax>()).BaseKeyword);
                break;
            case "allocator":
                Assert.Equal(token.Location.Span, SyntaxNavigator.GetSpan(Assert.Single(enclosing.OfType<NewExpressionSyntax>()).Allocator!));
                break;
            case "generic":
                Assert.NotNull(Assert.Single(enclosing.OfType<NamedTypeSyntax>()).TypeArguments);
                break;
        }
        int declaration = example.Marked.IndexOf("/*@def*/", StringComparison.Ordinal);
        if (declaration >= 0)
            await AssertDefinitionAsync(client, uri, applied.Text, start, declaration, example.Label);
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
    }

    [Fact]
    public async Task PlausibleWrongInsertTextBindsTheDecoyEvenWhenLabelAndDiagnosticsLookCorrect()
    {
        const string source = "namespace Application; int Read(int value, int decoy) { return va; }";
        int start = source.LastIndexOf("va", StringComparison.Ordinal);
        using var directory = new TestDirectory();
        string uri = DocumentUri.FromPath(directory.Write("main.xe", source)).AbsoluteUri;
        await using var client = new LspProcessClient(Path.Combine(AppContext.BaseDirectory, "xenon.dll"));
        await OpenAsync(client, uri, source);
        var item = await CompletionAsync(client, uri, source, start + 2, "value");
        var correct = ApplyClientReplace(source, start + 2, item);
        var mutated = JsonNode.Parse(item.GetRawText())!.AsObject();
        mutated["insertText"] = "decoy";
        var incorrect = ApplyClientReplace(source, start + 2, JsonSerializer.SerializeToElement(mutated));
        Assert.NotEqual(correct.Text, incorrect.Text);
        var diagnostics = await ChangeAsync(client, uri, 2, incorrect.Text);
        Assert.DoesNotContain(diagnostics.EnumerateArray(), d => d.GetProperty("severity").GetInt32() == 1);
        await AssertDefinitionAsync(client, uri, incorrect.Text, start, source.IndexOf("decoy", StringComparison.Ordinal), "decoy");
        _ = await ChangeAsync(client, uri, 3, correct.Text);
        await AssertDefinitionAsync(client, uri, correct.Text, start, source.IndexOf("value", StringComparison.Ordinal), "value");
        Assert.Equal((0, string.Empty), await client.ShutdownAsync());
    }

    private static async Task OpenAsync(LspProcessClient client, string uri, string text)
    {
        await client.RequestAsync("initialize", new { rootUri = uri, capabilities = new { } });
        await client.NotifyAsync("initialized", new { });
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, version = 1, languageId = "xenon", text } });
    }

    private static async Task<JsonElement> CompletionAsync(LspProcessClient client, string uri, string source, int cursor, string label)
    {
        var response = await client.RequestAsync("textDocument/completion", new { textDocument = new { uri },
            position = LspTextCoordinates.ToPosition(SourceText.From(source), cursor) });
        var list = response.GetProperty("result");
        Assert.False(list.TryGetProperty("itemDefaults", out _), "Review the new completionList.itemDefaults before applying it.");
        return Assert.Single(list.GetProperty("items").EnumerateArray(), item => item.GetProperty("label").GetString() == label);
    }

    // Model replace-mode for the ordinary identifier items published by this server.
    // The contract suite exercises other protocol shapes; a new wire form requires a new consumer here.
    private static (int Start, int End, string Text) ApplyClientReplace(string source, int cursor, JsonElement item)
    {
        Assert.DoesNotContain(item.EnumerateObject(), p => p.Name is "textEdit" or "textEditText" or "additionalTextEdits" or "command" or "insertTextMode");
        Assert.True(!item.TryGetProperty("insertTextFormat", out var format) || format.GetInt32() == 1);
        var tree = SyntaxTree.Parse(SourceText.From(source));
        var word = tree.Tokens.FirstOrDefault(t => (t.Kind == SyntaxKind.IdentifierToken || SyntaxFacts.IsKeyword(t.Kind)) &&
            t.Location.Span.Start <= cursor && cursor <= t.Location.Span.End);
        int start = word?.Location.Span.Start ?? cursor;
        int end = word?.Location.Span.End ?? cursor;
        string insertion = (item.TryGetProperty("insertText", out var explicitText) ? explicitText : item.GetProperty("label")).GetString()!;
        return (start, end, source[..start] + insertion + source[end..]);

    }

    private static async Task<JsonElement> ChangeAsync(LspProcessClient client, string uri, int version, string text)
    {
        await client.NotifyAsync("textDocument/didChange", new { textDocument = new { uri, version }, contentChanges = new[] { new { text } } });
        var publication = await client.WaitForNotificationAsync("textDocument/publishDiagnostics", m =>
            m.GetProperty("params").GetProperty("uri").GetString() == uri &&
            m.GetProperty("params").GetProperty("version").GetInt32() == version);
        return publication.GetProperty("params").GetProperty("diagnostics");
    }

    private static async Task AssertDefinitionAsync(LspProcessClient client, string uri, string text, int start, int declaration, string spelling)
    {
        var source = SourceText.From(text);
        var reply = await client.RequestAsync("textDocument/definition", new { textDocument = new { uri },
            position = LspTextCoordinates.ToPosition(source, start) });
        var target = Assert.Single(reply.GetProperty("result").EnumerateArray());
        Assert.Equal(uri, target.GetProperty("uri").GetString());
        var actual = target.GetProperty("range").Deserialize<LspRange>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(new LspRange(LspTextCoordinates.ToPosition(source, declaration),
            LspTextCoordinates.ToPosition(source, declaration + spelling.Length)), actual);
    }
}
