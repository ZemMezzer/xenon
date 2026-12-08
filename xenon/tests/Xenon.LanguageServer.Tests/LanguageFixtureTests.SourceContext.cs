using Xenon.Compiler;
using Xenon.Compiler.Semantics;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;

namespace Xenon.LanguageServer.Tests;

public sealed partial class LanguageFixtureTests
{
    private static string? CompilerReceiverType(SyntaxNode[] enclosing, SyntaxToken? token, SemanticModel model)
    {
        if (token is null) return null;
        foreach (var owner in enclosing.Reverse())
        {
            ExpressionSyntax? receiver = owner switch
            {
                MemberAccessExpressionSyntax m when m.MemberToken == token || m.OperatorToken == token => m.Receiver,
                IndexExpressionSyntax i when i.Arguments.Any(arg => SyntaxNavigator.GetSpan(arg) is var span &&
                    span.Start <= token.Location.Span.Start && token.Location.Span.End <= span.End) => i.Receiver,
                _ => null,
            };
            if (receiver is null) continue;
            var type = model.GetSymbolInfo(receiver).Symbol is FieldSymbol field ? field.Type : model.GetTypeInfo(receiver).Type;
            return type.ToDisplayString();
        }
        return null;
    }

    private sealed record ObservedTrivia(string Kind, int Start, string Spelling);

    private static ObservedTrivia? CompilerTrivia(SyntaxTree tree, SyntaxToken? anchor, int offset)
    {
        string source = tree.Source.Text;
        foreach (var directive in tree.ConditionalDirectives)
            if (directive.Start == offset)
                return new("directive", offset, source[directive.Start..directive.End]);
        if (anchor?.LeadingDocumentation is not { } attached || offset >= anchor.Location.Span.Start) return null;
        var lines = source[offset..anchor.Location.Span.Start].TrimEnd().ReplaceLineEndings("\n").Split('\n');
        if (lines.Any(line => !line.TrimStart().StartsWith("///", StringComparison.Ordinal))) return null;
        var comment = string.Join("\n", lines.Select(line => line.TrimStart()[3..].TrimStart(' ')));
        return comment == attached.ReplaceLineEndings("\n") ? new("documentation", offset, "///") : null;
    }

    [Theory]
    [InlineData("pin")]
    [InlineData("storage")]
    public void UnknownMemberEvidenceIdentifiesTheActualReceiverOfTheFailedAccess(string wrapper)
    {
        string prefix = $"struct Node {{ public int Count; }} struct Box {{ public {wrapper}<Node> Value; }} ";
        foreach (var (receiver, expected) in new[] { ("bag.Value", wrapper + "<Node>"), ("plain", "Node") })
        {
            var tree = SyntaxTree.Parse(SourceText.From(prefix + $"int Read(Box& bag, Node plain) {{ return {receiver}.Missing; }}"));
            var compilation = Compilation.Create([tree]);
            Assert.Contains(compilation.Diagnostics, d => d.Id == "XE2064");
            var token = tree.Tokens.Single(t => t.Text == "Missing");
            var owners = SyntaxNavigator.DescendantNodesAndSelf(tree.Root).Where(node => SyntaxNavigator.GetSpan(node) is var span &&
                span.Start <= token.Location.Span.Start && token.Location.Span.End <= span.End).ToArray();
            Assert.Equal(expected, CompilerReceiverType(owners, token, compilation.GetSemanticModel(tree)));
        }
    }

    [Fact]
    public void NestedCallsOfTheSameFunctionHaveDifferentArgumentOwners()
    {
        var tree = SyntaxTree.Parse(SourceText.From("int F(int x) { return x; } int G() { return F(F(1)); }"));
        var model = Compilation.Create([tree]).GetSemanticModel(tree);
        var calls = SyntaxNavigator.DescendantNodesAndSelf(tree.Root).OfType<CallExpressionSyntax>()
            .OrderBy(call => call.OpenParenthesisToken.Location.Span.Start).ToArray();
        Assert.Equal(2, calls.Length);
        var outer = FindCompilerCallee([calls[0]], Assert.IsType<NameExpressionSyntax>(calls[0].Target).IdentifierToken, model);
        var inner = FindCompilerCallee([calls[1]], Assert.IsType<NameExpressionSyntax>(calls[1].Target).IdentifierToken, model);
        Assert.Equal(inner!.Bounds, Assert.Single(NestedArgumentLists(tree.Root, outer!.Bounds, model)!));
        Assert.Null(NestedArgumentLists(tree.Root, inner.Bounds, model));
    }
}
