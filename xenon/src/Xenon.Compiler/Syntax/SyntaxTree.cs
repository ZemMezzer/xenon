using System.Collections.Immutable;
using Xenon.Compiler.Diagnostics;
using Xenon.Compiler.Text;

namespace Xenon.Compiler.Syntax;

public readonly record struct SyntaxCompletionContext(ImmutableArray<string> Keywords, bool KeywordsOnly)
{
    public bool IsSuppressed { get; private init; }
    internal static SyntaxCompletionContext Suppressed => new([], false) { IsSuppressed = true };
}

public sealed class SyntaxTree
{
    private SyntaxTree(
        SourceText source,
        CompilationUnitSyntax root,
        ImmutableArray<SyntaxToken> tokens,
        ImmutableArray<Diagnostic> diagnostics, ConditionalCompilationOptions conditionalOptions, bool targetDependent,
        ImmutableArray<TextSpan> directives, ImmutableArray<TextSpan> excludedCarets)
    {
        Source = source;
        Root = root;
        Tokens = tokens;
        Diagnostics = diagnostics;
        ConditionalOptions = conditionalOptions;
        IsTargetDependent = targetDependent;
        ConditionalDirectives = directives;
        _excludedCarets = excludedCarets;
    }


    public SourceText Source { get; }

    public SourceFileId SourceFileId => Source.FileId;

    public CompilationUnitSyntax Root { get; }

    public ImmutableArray<SyntaxToken> Tokens { get; }

    public ImmutableArray<Diagnostic> Diagnostics { get; }

    public ConditionalCompilationOptions ConditionalOptions { get; }
    public bool IsTargetDependent { get; }
    public ImmutableArray<TextSpan> ConditionalDirectives { get; }
    public bool HasConditionalDirectives => !ConditionalDirectives.IsEmpty;

    private sealed record KeywordResult(int Position, SyntaxCompletionContext Context);
    private readonly ImmutableArray<TextSpan> _excludedCarets;
    private KeywordResult? _lastKeywordResult;

    /// <summary>Valid keyword starts at a caret in this immutable syntax snapshot, including incomplete source.</summary>
    public ImmutableArray<string> GetCompletionKeywords(int position, CancellationToken cancellationToken = default)
        => GetCompletionContext(position, cancellationToken).Keywords;

    /// <summary>Whether inserting an ordinary name or keyword here would split excluded text or a non-word token.</summary>
    public bool IsCompletionSuppressed(int position)
    {
        var token = GetTokenAtPosition(position);
        if (token is not null && token.Location.Span.Start < position &&
            token.Kind != SyntaxKind.IdentifierToken && !SyntaxFacts.IsKeyword(token.Kind))
            return true;

        // These are inclusive caret bounds, including EOF in unterminated text.
        return _excludedCarets.Any(span => span.Start <= position && position <= span.End);
    }

    /// <summary>Returns the parser's keyword candidates and whether this position admits ordinary names.</summary>
    public SyntaxCompletionContext GetCompletionContext(int position, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(position, Source.Length);
        cancellationToken.ThrowIfCancellationRequested();
        var cached = Volatile.Read(ref _lastKeywordResult);
        if (cached?.Position == position) return cached.Context;
        var context = IsCompletionSuppressed(position) ? SyntaxCompletionContext.Suppressed
            : Parser.GetCompletionContext(this, position, cancellationToken);
        Volatile.Write(ref _lastKeywordResult, new KeywordResult(position, context));
        return context;
    }

    /// <summary>Returns the token containing the offset, including the zero-width end-of-file token at EOF.</summary>
    public SyntaxToken? GetTokenAtPosition(int position)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(position, Source.Length);
        var tokens = Tokens;
        int low = 0, high = tokens.Length - 1;
        while (low <= high)
        {
            int middle = low + (high - low) / 2;
            var token = tokens[middle];
            var span = token.Location.Span;
            if (position < span.Start) high = middle - 1;
            else if (position == span.Start || position < span.End) return token;
            else low = middle + 1;
        }
        return null;
    }

    public static SyntaxTree Parse(SourceText source, CancellationToken cancellationToken = default,
        ConditionalCompilationOptions? conditionalOptions = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        conditionalOptions ??= ConditionalCompilationOptions.Default;
        LexedSource lexed = LexedSource.Lex(source, conditionalOptions, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var parser = new Parser(lexed.Tokens);
        CompilationUnitSyntax root = parser.ParseCompilationUnit();
        var diagnostics = Diagnostic.CollectSyntaxDiagnostics(lexed.Diagnostics.Concat(parser.Diagnostics));
        return new SyntaxTree(source, root, lexed.Tokens, diagnostics, conditionalOptions,
            lexed.IsTargetDependent, lexed.ConditionalDirectives, lexed.ExcludedCarets);
    }
}
