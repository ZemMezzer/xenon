using System.Collections.Immutable;
using Xenon.Compiler.Diagnostics;
using Xenon.Compiler.Text;

namespace Xenon.Compiler.Syntax;

public sealed class SyntaxTree
{
    private SyntaxTree(
        SourceText source,
        CompilationUnitSyntax root,
        ImmutableArray<SyntaxToken> tokens,
        ImmutableArray<Diagnostic> diagnostics, ConditionalCompilationOptions conditionalOptions, bool targetDependent,
        ImmutableArray<TextSpan> directives)
    {
        Source = source;
        Root = root;
        Tokens = tokens;
        Diagnostics = diagnostics;
        ConditionalOptions = conditionalOptions;
        IsTargetDependent = targetDependent;
        ConditionalDirectives = directives;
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
            lexed.IsTargetDependent, lexed.ConditionalDirectives);
    }
}
