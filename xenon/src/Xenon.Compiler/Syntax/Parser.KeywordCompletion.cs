using System.Collections.Immutable;
using Xenon.Compiler.Text;

namespace Xenon.Compiler.Syntax;

internal sealed partial class Parser
{
    private static readonly ImmutableArray<string> TypeKeywords = [.. SyntaxFacts.GetKeywordTexts()
        .Where(word => SyntaxFacts.IsTypeName(SyntaxFacts.GetKeywordKind(word)))];
    private static readonly ImmutableArray<string> StackArrayKeywords = [.. TypeKeywords
        .Where(word => word != "void" && SyntaxFacts.IsPrimitiveTypeKeyword(SyntaxFacts.GetKeywordKind(word)))];
    private SyntaxToken? _keywordCursor;
    private CancellationToken _completionCancellation;
    private HashSet<string>? _keywords;
    private bool _keywordsOnly;
    private HashSet<string>? _excludedKeywords;
    private bool _asyncBody, _instanceBody;
    private int _loopDepth, _switchDepth;

    private bool AtKeywordCursor => _keywordCursor is not null && ReferenceEquals(Current, _keywordCursor);
    private sealed class CursorReached : Exception;

    internal static SyntaxCompletionContext GetCompletionContext(SyntaxTree tree, int position, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var parser = new Parser(tree.Tokens) { _completionCancellation = cancellationToken, _keywords = [] };
        var tokens = parser._tokens;
        int index = tokens.FindIndex(t => t.Location.Span.End >= position);
        var token = tokens[index];
        var span = token.Location.Span;
        bool word = SyntaxFacts.IsKeyword(token.Kind) || token.Kind == SyntaxKind.IdentifierToken;
        bool replacing = word && span.Start <= position && position <= span.End;
        if (!replacing && position > span.Start && position < span.End) return new([], false);
        if (!replacing && position == span.End && token.Kind != SyntaxKind.EndOfFileToken) index++;
        // Keep the suffix for grammatical lookahead (especially generic arguments). Stop at
        // the first consumption or recovery at the cursor so later productions add no words.
        var cursor = new SyntaxToken(SyntaxKind.IdentifierToken,
            new TextLocation(tree.Source, new TextSpan(position, 0)), "_");
        parser._keywordCursor = cursor;
        if (replacing) tokens[index] = cursor;
        else tokens.Insert(index, cursor);
        try { parser.ParseCompilationUnit(); }
        catch (CursorReached) { }
        if (parser._excludedKeywords is not null) parser._keywords.ExceptWith(parser._excludedKeywords);
        return new([.. parser._keywords.Order(StringComparer.Ordinal)], parser._keywordsOnly);
    }

    private void Offer(params ReadOnlySpan<string> words)
    {
        foreach (string word in words) _keywords!.Add(word);
    }

    private void ExcludeUsed(params ReadOnlySpan<SyntaxToken?> modifiers)
    {
        foreach (var modifier in modifiers)
            if (modifier is not null) (_excludedKeywords ??= []).Add(modifier.Text);
    }

    private void OfferAccessors(ImmutableArray<PropertyAccessorDeclarationSyntax>.Builder accessors)
    {
        if (!accessors.Any(a => a.IsGetter)) Offer("get");
        if (!accessors.Any(a => a.IsSetter)) Offer("set");
    }

    private void OfferTypeNames()
    {
        _keywords!.UnionWith(TypeKeywords);
    }

    private void OfferTypes(bool allowInference)
    {
        OfferTypeNames();
        Offer("const", "readonly");
        if (allowInference) Offer("var");
    }

    private void OfferExpression()
    {
        _keywords!.UnionWith(StackArrayKeywords);
        Offer("true", "false", "null", "new", "cast", "sizeof", "alignof", "offsetof", "lock", "move",
            "function", "async", "atomic", "free", "malloc", "calloc", "delete", "destruct");
        if (_asyncBody) Offer("await");
        if (_instanceBody) Offer("this");
    }

    private void OfferFileStart()
    {
        Offer("using", "namespace");
        OfferTopLevel(accessibility: true);
    }

    private void OfferTopLevel(bool accessibility)
    {
        OfferTypes(allowInference: false);
        Offer("struct", "allocator", "template", "enum", "interface", "static", "sealed", "abstract", "extern", "export", "async");
        if (accessibility) Offer("public", "internal", "private");
    }

    private void OfferStructMembers(SyntaxToken? access, SyntaxToken? staticModifier, SyntaxToken? threadlocal,
        SyntaxToken? dispatch, SyntaxToken? readOnly, SyntaxToken? asyncModifier, SyntaxToken? allocator)
    {
        ExcludeUsed(access, staticModifier, threadlocal, dispatch, readOnly, asyncModifier, allocator);
        if (access is null) Offer("public", "private", "internal", "protected");
        if (staticModifier is null && dispatch is null && allocator is null) Offer("static");
        if (staticModifier is null && dispatch is null && threadlocal is null) Offer("virtual", "override", "abstract");
        if (staticModifier is not null && threadlocal is null) Offer("threadlocal");
        if (readOnly is null && allocator is null) Offer("readonly");
        if (asyncModifier is null && allocator is null) Offer("async");
        if (staticModifier is null && readOnly is null && allocator is null) Offer("allocator", "const");
    }

    private StatementSyntax ParseLoopBody()
    {
        _loopDepth++;
        var body = ParseStatement();
        _loopDepth--;
        return body;
    }

    private BlockStatementSyntax ParseCallableBody(bool isAsync, bool isInstance)
    {
        if (_keywordCursor is null) return ParseBlockStatement();
        var enclosing = (_asyncBody, _instanceBody, _loopDepth, _switchDepth);
        (_asyncBody, _instanceBody, _loopDepth, _switchDepth) = (isAsync, isInstance, 0, 0);
        var body = ParseBlockStatement();
        (_asyncBody, _instanceBody, _loopDepth, _switchDepth) = enclosing;
        return body;
    }
}
