using Xenon.Compiler;
using Xenon.Compiler.Semantics;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;

namespace Xenon.LanguageServer.Tests;

public sealed partial class LanguageFixtureTests
{
    private sealed record VisibleLocal(string Signature, int DeclarationStart, int DeclarationLength);

    private static VisibleLocal[] VisibleLocalsAtCaret(SemanticModel model, SyntaxTree tree, int offset) =>
        model.GetCompletionSymbols(tree, offset)
            .Where(symbol => EditorSymbolClassifier.GetKind(symbol) == EditorSymbolKind.LocalVariable)
            .SelectMany(symbol => symbol.Locations.Where(location => location.Source == tree.Source)
                .Select(location => new VisibleLocal(symbol.ToDisplayString(SymbolDisplayFormat.Signature),
                    location.Span.Start, location.Span.Length)))
            .OrderBy(local => local.DeclarationStart)
            .ToArray();

    [Theory]
    [InlineData("int /*@target*/answer = 42; var sample = \"/*@caret*/answer\";", true)]
    [InlineData("{ int /*@target*/answer = 42; } var sample = \"/*@caret*/answer\";", false)]
    [InlineData("{ int /*@target*/answer = 42; } { int /*@other*/answer = 1; var sample = \"/*@caret*/answer\"; }", false)]
    public void ExcludedCompletionEvidenceRequiresTheLocalInScopeAtThisCaret(string body, bool expectedVisible)
    {
        var marked = MarkedText.Parse("namespace Scope; int Read() { " + body + " return 0; }");
        var compilation = Compilation.Create(marked.Source);
        Assert.Empty(compilation.Diagnostics);
        var tree = compilation.SyntaxTrees.Single();
        int caret = marked.Offsets["caret"];
        Assert.True(tree.GetCompletionContext(caret).IsSuppressed);
        var locals = VisibleLocalsAtCaret(compilation.GetSemanticModel(tree), tree, caret);
        const string name = "answer";
        Assert.Equal(expectedVisible, locals.Contains(new VisibleLocal("int answer", marked.Offsets["target"], name.Length)));
        if (marked.Offsets.TryGetValue("other", out int other))
            Assert.Contains(new VisibleLocal("int answer", other, name.Length), locals);
    }
}
