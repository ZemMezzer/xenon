using System.Text.Json;
using Xenon.Compiler.Syntax;
using Xenon.ProjectSystem.LanguageServices;

if (args is not [("--write" or "--check"), var path])
{
    Console.Error.WriteLine("Usage: Xenon.EditorVocabulary (--write|--check) <vocabulary.json>");
    return 2;
}

var keywords = SyntaxFacts.GetKeywordTexts()
    .GroupBy(word => DocumentLanguageServices.ClassifyLanguageToken(SyntaxFacts.GetKeywordKind(word))
            ?? throw new InvalidOperationException($"Unclassified keyword '{word}'"))
    .OrderBy(group => group.Key.ToString(), StringComparer.Ordinal)
    .ToDictionary(group => group.Key.ToString(), group => group.Order(StringComparer.Ordinal).ToArray());
var fixedTokens = SyntaxFacts.FixedTokens.OrderBy(item => item.Key, StringComparer.Ordinal)
    .ToDictionary(item => item.Key, item => item.Value.ToString());
var suffixes = SyntaxFacts.NumericSuffixes.Where(item => item.Value != NumericLiteralSuffix.None)
    .OrderBy(item => item.Key, StringComparer.Ordinal)
    .ToDictionary(item => item.Key, item => item.Value is NumericLiteralSuffix.Float or NumericLiteralSuffix.Double
        ? "float" : "integer");
var contextualOperations = SyntaxFacts.GetEditorKeywordTexts().Where(SyntaxFacts.IsContextualOperation).ToArray();
var json = JsonSerializer.Serialize(new { keywords, contextualOperations, fixedTokens, suffixes,
    reservedPrefix = SyntaxFacts.ReservedIdentifierPrefix },
    new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n") + "\n";
if (args[0] == "--write")
{
    File.WriteAllText(path, json);
    return 0;
}
if (File.Exists(path) && File.ReadAllText(path).ReplaceLineEndings("\n") == json) return 0;
Console.Error.WriteLine($"Compiler vocabulary differs from '{path}'. Regenerate it and review the grammar changes.");
return 1;
