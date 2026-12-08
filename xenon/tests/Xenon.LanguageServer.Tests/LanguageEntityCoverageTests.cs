using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Xenon.Compiler.Diagnostics;
using Xenon.Compiler.Semantics;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;
using Xenon.ProjectSystem.LanguageServices;

namespace Xenon.LanguageServer.Tests;

public sealed class LanguageEntityCoverageTests
{
    private static JsonElement Inventory => JsonSerializer.Deserialize<JsonElement>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "language-entities.json")));

    private static Type[] ConcreteSubtypes(Type parent) => parent.Assembly.GetTypes()
        .Where(type => !type.IsAbstract && parent.IsAssignableFrom(type)).ToArray();

    [Fact]
    public void EverySyntaxKindComesFromAReviewedNodeOrLexerDecision()
    {
        var reviewed = Inventory.GetProperty("syntaxNodes").Deserialize<Dictionary<string, SyntaxKind>>(
            new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } })!;
        var nodes = ConcreteSubtypes(typeof(SyntaxNode));
        Assert.Equal(reviewed.Keys.Order(StringComparer.Ordinal), nodes.Select(t => t.Name).Order(StringComparer.Ordinal));
        foreach (Type node in nodes)
        {
            // Kind is a constant property on each concrete AST record, independent of its children.
            var instance = (SyntaxNode)RuntimeHelpers.GetUninitializedObject(node);
            Assert.Equal(reviewed[node.Name], instance.Kind);
        }

        SyntaxKind[] dynamicTokens = [SyntaxKind.BadToken, SyntaxKind.EndOfFileToken, SyntaxKind.IdentifierToken,
            SyntaxKind.IntegerLiteralToken, SyntaxKind.FloatingPointLiteralToken, SyntaxKind.StringLiteralToken,
            SyntaxKind.CharacterLiteralToken];
        var keywords = SyntaxFacts.GetKeywordTexts().Select(SyntaxFacts.GetKeywordKind).ToArray();
        Assert.All(keywords, kind => Assert.True(DocumentLanguageServices.ClassifyLanguageToken(kind) is not null,
            $"The editor needs a classification for {kind}."));
        SyntaxKind[] punctuation = [SyntaxKind.OpenParenthesisToken, SyntaxKind.CloseParenthesisToken,
            SyntaxKind.OpenBracketToken, SyntaxKind.CloseBracketToken, SyntaxKind.OpenBraceToken, SyntaxKind.CloseBraceToken,
            SyntaxKind.SemicolonToken, SyntaxKind.CommaToken, SyntaxKind.ColonToken, SyntaxKind.DotToken];
        var uncoloredFixed = SyntaxFacts.FixedTokens.Values.Where(kind => DocumentLanguageServices.ClassifyLanguageToken(kind) is null);
        Assert.Equal(punctuation.Order(), uncoloredFixed.Order());
        Assert.Equal(Enum.GetValues<SyntaxKind>(), reviewed.Values.Distinct().Concat(dynamicTokens)
            .Concat(keywords).Concat(SyntaxFacts.FixedTokens.Values).Order());
    }

    [Fact]
    public void EveryConcreteSymbolIncludingTypesHasBeenReviewed()
    {
        var expected = Inventory.GetProperty("symbolClasses").Deserialize<string[]>()!;
        Assert.Equal(expected.Order(StringComparer.Ordinal), ConcreteSubtypes(typeof(Symbol)).Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.Equal(EditorSymbolKind.Unclassified, EditorSymbolClassifier.GetKind(new ErrorSymbol()));
    }

    [Fact]
    public void WireLegendPreservesEveryClassificationAndModifierBit()
    {
        Assert.Equal(Inventory.GetProperty("semanticTokenTypes").Deserialize<string[]>(), LspCoreIntelligence.SemanticTokenTypes);
        Assert.Equal(Inventory.GetProperty("semanticTokenModifiers").Deserialize<string[]>(), LspCoreIntelligence.SemanticTokenModifiers);
        foreach (var kind in Enum.GetValues<ClassificationKind>())
            Assert.Equal(JsonNamingPolicy.CamelCase.ConvertName(kind.ToString()), LspCoreIntelligence.SemanticTokenTypes[(int)kind]);
        for (int index = 0; index < LspCoreIntelligence.SemanticTokenModifiers.Length; index++)
        {
            var modifier = (ClassificationModifiers)(1 << index);
            Assert.True(Enum.IsDefined(modifier));
            Assert.Equal(JsonNamingPolicy.CamelCase.ConvertName(modifier.ToString()), LspCoreIntelligence.SemanticTokenModifiers[index]);
        }
    }

    [Fact]
    public void DiagnosticCodesBelongToReviewedCompilerFamilies()
    {
        var codes = typeof(DiagnosticIds).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral).Select(field => (string)field.GetRawConstantValue()!).ToArray();
        Assert.All(codes, code => Assert.Matches("^XE[0-9]{4}$", code));
        Assert.Equal(new[] { "XE00", "XE08", "XE10", "XE11", "XE20", "XE21", "XE22", "XE26" },
            codes.Select(code => code[..4]).Distinct().Order(StringComparer.Ordinal));
        // C# inlines diagnostic constants at their call sites. Inspecting the emitted string heap
        // also catches a new literal code supplied directly by a producer outside DiagnosticIds.
        using var file = File.OpenRead(typeof(DiagnosticIds).Assembly.Location);
        using var binary = new PEReader(file);
        var metadata = binary.GetMetadataReader();
        for (var handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = metadata.GetNextHandle(handle))
        {
            var literal = metadata.GetUserString(handle);
            if (System.Text.RegularExpressions.Regex.IsMatch(literal, "^XE[0-9]{4}$"))
                Assert.Contains(literal, codes);
        }
    }
}
