using Xenon.ProjectSystem;
using Xenon.ProjectSystem.LanguageServices;
using Xunit;

namespace Xenon.Compiler.Tests.ProjectSystem;

public sealed class ContextualKeywordTests
{
    [Theory]
    [InlineData("//$$ note")]
    [InlineData("// cou$$nter")]
    [InlineData("// line ends here$$\r\nreturn counter; }")]
    [InlineData("/// 🌒 doc$$umentation")]
    [InlineData("/*$$ note */")]
    [InlineData("/* first\r\n🌒 cou$$nter */")]
    [InlineData("/* note *$$/")]
    [InlineData("/** doc$$umentation */")]
    [InlineData("/* unterminated at EOF$$")]
    [InlineData("var s = \"$$\";")]
    [InlineData("var s = \"🌒cou$$nter\";")]
    [InlineData("var s = \"counter$$\";")]
    [InlineData("var s = \"\\$$\"counter\";")]
    [InlineData("var s = \"unterminated$$")]
    [InlineData("var s = \"trailing escape\\$$")]
    [InlineData("var c = '$$x';")]
    [InlineData("var c = '🌒$$';")]
    [InlineData("var c = '\\$$n';")]
    [InlineData("var c = 'x$$")]
    [InlineData("var c = '\\$$")]
    [InlineData("return 12$$34;")]
    [InlineData("return 1.2$$5f;")]
    [InlineData("return 1 <$$= 2;")]
    [InlineData("\r\n#i$$f OFF\r\n#endif")]
    [InlineData("\r\n#if OFF\r\ncounter$$;\r\n#endif")]
    [InlineData("\r\n#if OFF\r\n\r\n$$")]
    public async Task ExcludedCaretsSuppressTheWholeTypedCompletionList(string tail)
    {
        const string prefix = "namespace Tools; struct Cell { public int Value; } int Read(Cell cell, int counter) { ";
        string marked = prefix + tail;
        int offset = marked.IndexOf("$$", StringComparison.Ordinal);
        using var directory = new WorkspaceTestDirectory();
        using var workspace = Workspace.CreateOpenLooseDocument(directory.PathOf("main.xe"),
            marked.Remove(offset, 2), new DocumentVersion(1));
        var snapshot = workspace.CurrentSnapshot;
        var document = snapshot.Documents.Single();
        var context = document.SyntaxTree.GetCompletionContext(offset);
        Assert.True(context.IsSuppressed);
        Assert.Empty(context.Keywords);
        Assert.Empty(await new DocumentLanguageServices(snapshot, document.Id).GetCompletionsAsync(offset));
    }

    [Theory]
    [InlineData("return $$/*note*/ counter;", "counter")]
    [InlineData("return /*note*/$$counter;", "counter")]
    [InlineData("// note\r\n$$return counter;", "counter")]
    [InlineData("var s = $$\"🌒\";", "counter")]
    [InlineData("var s = \"🌒\"$$;", "counter")]
    [InlineData("var c = 'x'$$;", "counter")]
    [InlineData("var s = \"x\"; $$return counter;", "return")]
    [InlineData("return $$counter;", "counter")]
    [InlineData("return cell.$$Value;", "Value")]
    [InlineData("delete(new Tools.$$Cell());", "Cell")]
    [InlineData("\r\n#if OFF\r\nbad syntax\r\n#else\r\nreturn $$counter;\r\n#endif", "counter")]
    public async Task CodeBoundariesAndSpecializedContextsPreserveTypedCompletions(string tail, string label)
    {
        const string prefix = "namespace Tools; struct Cell { public int Value; } int Read(Cell cell, int counter) { ";
        string marked = prefix + tail + "\r\n}";
        int offset = marked.IndexOf("$$", StringComparison.Ordinal);
        using var directory = new WorkspaceTestDirectory();
        using var workspace = Workspace.CreateOpenLooseDocument(directory.PathOf("main.xe"),
            marked.Remove(offset, 2), new DocumentVersion(1));
        var snapshot = workspace.CurrentSnapshot;
        var document = snapshot.Documents.Single();
        Assert.False(document.SyntaxTree.GetCompletionContext(offset).IsSuppressed);
        var candidates = await new DocumentLanguageServices(snapshot, document.Id).GetCompletionsAsync(offset);
        Assert.Contains(candidates, c => c.Name == label);
    }

    [Theory]
    [InlineData("|")]
    [InlineData("ba|")]
    [InlineData("|base(1)")]
    public async Task ConstructorInitializerTargetOnlyOffersThisAndBase(string markedTarget)
    {
        const string prefix = "namespace Probe; struct Parent { public Parent(int n) {} } " +
            "struct Item : Parent { public Item(int count) : ";
        string marked = prefix + markedTarget + " {} }";
        int position = marked.IndexOf('|');
        using var directory = new WorkspaceTestDirectory();
        using var workspace = Workspace.CreateOpenLooseDocument(directory.PathOf("main.xe"),
            marked.Remove(position, 1), new DocumentVersion(1));
        var snapshot = workspace.CurrentSnapshot;
        var document = snapshot.Documents.Single();
        var context = document.SyntaxTree.GetCompletionContext(position);
        Assert.False(context.IsSuppressed);
        Assert.True(context.KeywordsOnly);
        Assert.Equal(new[] { "base", "this" }, context.Keywords.ToArray());
        var items = await new DocumentLanguageServices(snapshot, document.Id).GetCompletionsAsync(position);
        Assert.All(items, item => Assert.Null(item.Kind));
        Assert.Equal(new[] { "base", "this" }, items.Select(item => item.Name).Order().ToArray());
    }

    [Theory]
    [InlineData("|", "namespace using struct public", "return if await")]
    [InlineData("using Lib; |", "using namespace struct", "if return await")]
    [InlineData("namespace N; |", "struct interface async extern", "using namespace try")]
    [InlineData("namespace N; public |", "struct int async", "return public")]
    [InlineData("namespace N; struct S { | }", "virtual allocator int public", "namespace interface return try")]
    [InlineData("namespace N; interface I { | }", "async int readonly", "virtual allocator public struct")]
    [InlineData("namespace N; template X { |int M(); }", "public private static readonly", "internal protected return")]
    [InlineData("namespace N; struct S { public int P { | } }", "get set", "int return struct")]
    [InlineData("namespace N; struct S { public int P { get; |set; } }", "set", "get struct")]
    [InlineData("namespace N; interface I { async |int F(); }", "int readonly", "async return")]
    [InlineData("namespace N; interface I { readonly |int F(); }", "int async", "readonly public")]
    [InlineData("namespace N; struct S { public static bool operator |await(S& s, int n) { return true; } }", "await resolve reject", "if struct")]
    [InlineData("namespace N; int F<T>(T v) wh|ere T: I { return 1; }", "where", "int return")]
    [InlineData("namespace N; int F() | { return 1; }", "", "where return")]
    [InlineData("namespace N; struct S { S() : |() {} }", "this base", "new int return")]
    [InlineData("namespace N; void F(|) {}", "this int shared", "await var return")]
    [InlineData("namespace N; void F(int x, |) {}", "int readonly", "this var return")]
    [InlineData("namespace N; void F(Box<|> x) {}", "int unique", "return true var")]
    [InlineData("namespace N; int F() { return |; }", "true new int move", "return var namespace void await")]
    [InlineData("namespace N; void F() { | }", "if var using throw return move", "namespace catch await continue")]
    [InlineData("namespace N; void F() { while (true) { if (true) { | } } }", "continue break return", "namespace catch")]
    [InlineData("namespace N; void F() { try {} | }", "catch finally", "namespace await return if")]
    [InlineData("namespace N; void F() { for (|; true; ) {} }", "var int true", "return throw struct")]
    [InlineData("namespace N; async int F() { return aw|", "await true", "namespace return")]
    [InlineData("namespace N; struct S { async int F() { return |; } }", "await this true", "namespace var")]
    [InlineData("namespace N; struct S {} int F(this S self) { return |self; }", "new true", "this namespace")]
    [InlineData("namespace N; struct S { int F() { var f = function int() { return |; }; return 1; } }", "true new", "this await")]
    [InlineData("namespace N; async int F() { while(true) { var f = () => { | }; } }", "return var", "await break continue this")]
    [InlineData("namespace N; void F() { return /* incomplete */ |", "true new", "return if")]
    [InlineData("namespace N; void F() { // comment|\n}", "", "return int true")]
    [InlineData("namespace N; void F() { /* comment| */ }", "", "return int true")]
    [InlineData("namespace N; void F() { var x = \"ab|cd\"; }", "", "return int true")]
    [InlineData("#if UNUSED\n  |\n#endif\nnamespace N;", "", "namespace int return")]
    [InlineData("using Lib.|; namespace N;", "", "namespace true int")]
    public async Task KeywordsFollowTheParserAndSurfaceThroughTypedCompletion(string marked, string expected, string forbidden)
    {
        int offset = marked.IndexOf('|');
        string source = marked.Remove(offset, 1);
        using var directory = new WorkspaceTestDirectory();
        string path = directory.PathOf("main.xe");
        using var workspace = Workspace.CreateOpenLooseDocument(path, source, new DocumentVersion(1));
        var snapshot = workspace.CurrentSnapshot;
        var document = snapshot.Documents.Single();
        var keywords = document.SyntaxTree.GetCompletionKeywords(offset);
        var completions = await new DocumentLanguageServices(snapshot, document.Id).GetCompletionsAsync(offset);
        var typed = completions.Where(item => item.Kind is null).Select(item => item.Name).ToArray();
        foreach (string word in expected.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.Contains(word, keywords);
            Assert.Contains(word, typed);
        }
        foreach (string word in forbidden.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.DoesNotContain(word, keywords);
            Assert.DoesNotContain(word, typed);
        }
    }

    [Fact]
    public async Task ContextualAllocatorNameKeepsTheBoundParameterIdentity()
    {
        const string source = "namespace N; int Run(int allocator) { return allocator; }";
        using var directory = new WorkspaceTestDirectory();
        using var workspace = Workspace.CreateOpenLooseDocument(directory.PathOf("main.xe"), source, new DocumentVersion(1));
        var snapshot = workspace.CurrentSnapshot;
        var document = snapshot.Documents.Single();
        int position = source.LastIndexOf("allocator", StringComparison.Ordinal);
        var completions = await new DocumentLanguageServices(snapshot, document.Id).GetCompletionsAsync(position);
        var allocator = Assert.Single(completions.Where(item => item.Name == "allocator"));
        Assert.Equal(Xenon.Compiler.Semantics.EditorSymbolKind.Parameter, allocator.Kind);
    }
}
