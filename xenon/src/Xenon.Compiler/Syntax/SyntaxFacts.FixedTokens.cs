using System.Collections.Frozen;

namespace Xenon.Compiler.Syntax;

public static partial class SyntaxFacts
{
    public static IReadOnlyDictionary<string, SyntaxKind> FixedTokens { get; } =
        new Dictionary<string, SyntaxKind>(StringComparer.Ordinal)
        {
            ["("] = SyntaxKind.OpenParenthesisToken,
            [")"] = SyntaxKind.CloseParenthesisToken,
            ["{"] = SyntaxKind.OpenBraceToken,
            ["}"] = SyntaxKind.CloseBraceToken,
            ["["] = SyntaxKind.OpenBracketToken,
            ["]"] = SyntaxKind.CloseBracketToken,
            [";"] = SyntaxKind.SemicolonToken,
            [","] = SyntaxKind.CommaToken,
            [":"] = SyntaxKind.ColonToken,
            ["."] = SyntaxKind.DotToken,
            ["~"] = SyntaxKind.TildeToken,
            ["@"] = SyntaxKind.AtToken,
            ["++"] = SyntaxKind.PlusPlusToken,
            ["+="] = SyntaxKind.PlusEqualsToken,
            ["+"] = SyntaxKind.PlusToken,
            ["-->"] = SyntaxKind.CompareExchangeArrowToken,
            ["->"] = SyntaxKind.ArrowToken,
            ["--"] = SyntaxKind.MinusMinusToken,
            ["-="] = SyntaxKind.MinusEqualsToken,
            ["-"] = SyntaxKind.MinusToken,
            ["*="] = SyntaxKind.StarEqualsToken,
            ["*"] = SyntaxKind.StarToken,
            ["/="] = SyntaxKind.SlashEqualsToken,
            ["/"] = SyntaxKind.SlashToken,
            ["%="] = SyntaxKind.PercentEqualsToken,
            ["%"] = SyntaxKind.PercentToken,
            ["=>"] = SyntaxKind.FatArrowToken,
            ["=="] = SyntaxKind.EqualsEqualsToken,
            ["="] = SyntaxKind.EqualsToken,
            ["!="] = SyntaxKind.BangEqualsToken,
            ["!"] = SyntaxKind.BangToken,
            ["<->"] = SyntaxKind.SwapToken,
            ["<<="] = SyntaxKind.LessLessEqualsToken,
            ["<<"] = SyntaxKind.LessLessToken,
            ["<="] = SyntaxKind.LessOrEqualsToken,
            ["<"] = SyntaxKind.LessToken,
            [">>="] = SyntaxKind.GreaterGreaterEqualsToken,
            [">>"] = SyntaxKind.GreaterGreaterToken,
            [">="] = SyntaxKind.GreaterOrEqualsToken,
            [">"] = SyntaxKind.GreaterToken,
            ["&&"] = SyntaxKind.AmpersandAmpersandToken,
            ["&="] = SyntaxKind.AmpersandEqualsToken,
            ["&"] = SyntaxKind.AmpersandToken,
            ["||"] = SyntaxKind.PipePipeToken,
            ["|="] = SyntaxKind.PipeEqualsToken,
            ["|"] = SyntaxKind.PipeToken,
            ["^="] = SyntaxKind.CaretEqualsToken,
            ["^"] = SyntaxKind.CaretToken,
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<char, KeyValuePair<string, SyntaxKind>[]> FixedByStart =
        FixedTokens.GroupBy(item => item.Key[0]).ToFrozenDictionary(group => group.Key,
            group => group.OrderByDescending(item => item.Key.Length).ToArray());

    internal static SyntaxKind ReadFixedToken(ReadOnlySpan<char> source, out int width)
    {
        if (FixedByStart.TryGetValue(source[0], out var candidates))
            foreach (var candidate in candidates)
                if (source.StartsWith(candidate.Key, StringComparison.Ordinal))
                {
                    width = candidate.Key.Length;
                    return candidate.Value;
                }
        width = 1;
        return SyntaxKind.BadToken;
    }
}
