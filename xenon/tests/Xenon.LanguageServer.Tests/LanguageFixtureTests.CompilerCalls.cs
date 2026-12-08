using Xenon.Compiler.Semantics;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;

namespace Xenon.LanguageServer.Tests;

public sealed partial class LanguageFixtureTests
{
    private sealed record ArgumentBounds(int Start, int End);
    private sealed record CompilerCallee(ArgumentBounds Bounds, string[]? IntrinsicForms);

    private static ArgumentBounds[]? NestedArgumentLists(SyntaxNode root, ArgumentBounds? outer, SemanticModel model)
    {
        if (outer is null) return null;
        HashSet<ArgumentBounds> children = [];
        foreach (var node in SyntaxNavigator.DescendantNodesAndSelf(root))
        {
            var span = SyntaxNavigator.GetSpan(node);
            if (span.Start < outer.Start || span.End > outer.End) continue;
            foreach (var token in SyntaxNavigator.GetTokens(node))
                if (FindCompilerCallee([node], token, model) is { } call && call.Bounds != outer)
                    children.Add(call.Bounds);
        }
        return children.Count == 0 ? null : children.OrderBy(item => item.Start).ThenBy(item => item.End).ToArray();
    }

    private static CompilerCallee? FindCompilerCallee(SyntaxNode[] enclosing, SyntaxToken? token, SemanticModel model)
    {
        if (token is null) return null;
        foreach (var node in enclosing.Reverse())
        {
            var delimiters = node switch
            {
                CallExpressionSyntax call when SyntaxNavigator.GetSpan(call.Target).End == token.Location.Span.End =>
                    (call.OpenParenthesisToken, call.CloseParenthesisToken),
                IndexExpressionSyntax index when index.OpenBracketToken == token => (index.OpenBracketToken, index.CloseBracketToken),
                CastExpressionSyntax cast when cast.CastKeyword == token => (cast.OpenParenthesisToken, cast.CloseParenthesisToken),
                StructPositionalConstructionExpressionSyntax aggregate when aggregate.Type.NameToken == token =>
                    (aggregate.OpenBraceToken, aggregate.CloseBraceToken),
                ConstructorDeclarationSyntax constructor when constructor.BaseKeyword == token =>
                    (constructor.BaseOpenParenthesisToken, constructor.BaseCloseParenthesisToken),
                NewExpressionSyntax creation when creation.Type.NameToken == token =>
                    (creation.OpenDelimiterToken, creation.CloseDelimiterToken),
                NewExpressionSyntax { Allocator: NameExpressionSyntax provider } creation when provider.IdentifierToken == token =>
                    (creation.AllocatorOpenParenthesis, creation.AllocatorCloseParenthesis),
                FreeExpressionSyntax free when free.FreeKeyword == token => (free.OpenParenthesisToken, free.CloseParenthesisToken),
                TypeLayoutExpressionSyntax layout when layout.Keyword == token => (layout.OpenParenthesisToken, layout.CloseParenthesisToken),
                _ => default,
            };
            if (delimiters.Item1 is null || delimiters.Item2 is null) continue;
            string[]? forms = null;
            if (node is StructPositionalConstructionExpressionSyntax aggregateCall &&
                model.GetTypeInfo(aggregateCall).Type is StructTypeSymbol aggregateType)
                forms = [aggregateType.ToDisplayString() + " { " + string.Join(", ",
                    aggregateType.AllInstanceFields.Select(field => field.Type.ToDisplayString() + " " + field.Name)) + " }"];
            else if (node is NewExpressionSyntax { Allocator: { } providerExpression } context &&
                delimiters.Item1 == context.AllocatorOpenParenthesis && model.GetTypeInfo(context.Type).Type is StructTypeSymbol allocated &&
                AllocationRules.SelectConstructor(allocated, model.GetTypeInfo(providerExpression).Type) is { } contextConstructor)
                forms = [contextConstructor.ToDisplayString(SymbolDisplayFormat.Signature)];
            else if (node is CallExpressionSyntax && model.GetSymbolInfo(node).IndirectCallableType is { } callable)
                forms = [callable.ToDisplayString()];
            else if (node is TypeLayoutExpressionSyntax query)
            {
                string operands = query.CommaToken is null ? "type" : "type, field";
                forms = [$"{model.GetTypeInfo(query).Type.ToDisplayString()} {token.Text}({operands})"];
            }
            else if (model.GetSymbolInfo(node).Intrinsic is { } intrinsic)
                forms = intrinsic.GetSignatures().Select(signature => $"{signature.ReturnType} {intrinsic.Name}(" +
                    string.Join(", ", signature.Parameters.Select(parameter => $"{parameter.TypeDisplay} {parameter.Name}")) + ")").ToArray();
            return new(new(delimiters.Item1.Location.Span.End, delimiters.Item2.Location.Span.Start), forms);
        }
        return null;
    }
}
