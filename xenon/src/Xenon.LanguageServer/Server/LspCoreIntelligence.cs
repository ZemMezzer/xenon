using System.Text.Json;
using Xenon.Compiler.Diagnostics;
using Xenon.Compiler.Semantics;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;
using Xenon.LanguageServer.Protocol;
using Xenon.LanguageServer.Text;
using Xenon.ProjectSystem;
using Xenon.ProjectSystem.LanguageServices;
using static Xenon.LanguageServer.LspParameters;

namespace Xenon.LanguageServer;

/// <summary>Protocol translation for compiler/Workspace-owned intelligence.</summary>
internal static class LspCoreIntelligence
{
    internal static readonly string[] SemanticTokenTypes = Enum.GetNames<ClassificationKind>()
        .Select(JsonNamingPolicy.CamelCase.ConvertName).ToArray();
    internal static readonly string[] SemanticTokenModifiers = Enum.GetValues<ClassificationModifiers>()
        .Where(value => value != ClassificationModifiers.None)
        .Select(value => JsonNamingPolicy.CamelCase.ConvertName(value.ToString())).ToArray();

    public static async Task<object?> HandleDocumentRequestAsync(LanguageServerAnalysisContext context,
        string method, JsonElement parameters, bool hierarchicalDocumentSymbols)
    {
        var services = new DocumentLanguageServices(context.Snapshot, context.Document.Id, context.CancellationToken);
        var source = context.Document.EffectiveText;
        int position;
        try
        {
            if (method == "textDocument/inlayHint")
            {
                var span = LspTextCoordinates.ToTextSpan(source, ReadRange(RequireObject(parameters, "range")));
                if (span.Length == 0) return Array.Empty<LspInlayHint>();
                var hints = await services.GetInlayHintsAsync(span);
                return hints.Where(hint => hint.Position < span.End)
                    .Select(hint => new LspInlayHint(LspTextCoordinates.ToPosition(source, hint.Position),
                    ": " + hint.Type, Kind: 1)).ToArray();
            }
            position = method is "textDocument/documentSymbol" or "textDocument/semanticTokens/full"
                ? 0 : LspTextCoordinates.ToOffset(source, ReadPosition(RequireObject(parameters, "position")));
        }
        catch (ArgumentOutOfRangeException exception) { throw InvalidParams(exception.Message); }
        try
        {
            switch (method)
            {
                case "textDocument/hover":
                    var hover = await services.GetHoverAsync(position);
                    if (hover is null) return null;
                    string docs = hover.Documentation is null ? string.Empty : DocumentationMarkdown(hover.Documentation);
                    string markdown = $"```xenon\n{hover.Display}\n```" + (docs.Length == 0 ? "" : "\n\n" + docs);
                    return new LspHover(new LspMarkupContent("markdown", markdown), ToRange(source, hover.Span));
                case "textDocument/definition":
                case "textDocument/typeDefinition":
                    return (await services.GetDefinitionAsync(position, method == "textDocument/typeDefinition"))
                        ?.Select(ToLocation).ToArray();
                case "textDocument/references":
                    bool include = parameters.TryGetProperty("context", out _) &&
                        RequireObject(parameters, "context").TryGetProperty("includeDeclaration", out var flag) &&
                        (flag.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false,
                            _ => throw InvalidParams("'includeDeclaration' must be a boolean.") });
                    return (await services.GetReferencesAsync(position, include)).Select(ToLocation).ToArray();
                case "textDocument/implementation":
                    return (await services.GetImplementationsAsync(position)).Select(ToLocation).ToArray();
                case "textDocument/documentSymbol":
                    var outline = await services.GetDocumentSymbolsAsync();
                    if (hierarchicalDocumentSymbols) return outline.Select(item => DocumentSymbol(item, source)).ToList();
                    string uri = RequireDocumentUri(RequireObject(parameters, "textDocument"));
                    return FlatDocumentSymbols(outline, source, uri, null).ToArray();
                case "textDocument/completion":
                    var items = await services.GetCompletionsAsync(position, IsTriggerCharacter(parameters, ">") ? ">" : null);
                    return new LspCompletionList(false, items.Select(CompletionItem).ToArray());
                case "textDocument/signatureHelp":
                    var help = await services.GetSignatureHelpAsync(position);
                    return help is null ? null : new LspSignatureHelp(help.Candidates.Select(candidate =>
                        new LspSignatureInformation(candidate.Display,
                            candidate.Parameters.Select(parameter => new LspParameterInformation(
                                parameter.Display, string.IsNullOrWhiteSpace(parameter.Documentation) ? null :
                                    new LspMarkupContent("markdown", parameter.Documentation))).ToArray(),
                            candidate.Symbol is { } symbol ? Markup(symbol.Documentation) : null)).ToArray(), help.ActiveSignature, help.ActiveParameter);
                case "textDocument/semanticTokens/full":
                    return Encode(source, await services.GetSemanticClassificationsAsync());
                case "textDocument/prepareRename":
                    var target = await services.PrepareRenameAsync(position);
                    return new LspPrepareRename(ToRange(source, target.Span), target.Name);
                case "textDocument/rename":
                    string name = RequireString(parameters, "newName");
                    var locations = await services.GetRenameLocationsAsync(position, name);
                    return new LspWorkspaceEdit(locations.GroupBy(item => DocumentUri.FromPath(item.Path).AbsoluteUri)
                        .ToDictionary(group => group.Key, group => group.OrderByDescending(item => item.Span.Start)
                            .Select(item => new LspTextEdit(ToLocation(context.Snapshot, item).Range, name)).ToArray()));
                default:
                    throw new JsonRpcException(LspErrorCodes.MethodNotFound, $"Method '{method}' is not supported.");
            }
        }
        catch (RenameException exception) { throw InvalidParams(exception.Message); }
    }

    internal static LspDocumentSymbol DocumentSymbol(DocumentOutline node, SourceText source) => new()
    {
        Name = node.Symbol.ToDisplayString(SymbolDisplayFormat.ShortName),
        Detail = node.Symbol.ToDisplayString(SymbolDisplayFormat.Signature),
        Kind = SymbolKindNumber(EditorSymbolClassifier.GetKind(node.Symbol)),
        Range = ToRange(source, node.Span),
        SelectionRange = ToRange(source, node.Selection),
        Children = node.Children.Count == 0 ? null : node.Children.Select(child => DocumentSymbol(child, source)).ToList(),
    };

    private static IEnumerable<LspWorkspaceSymbol> FlatDocumentSymbols(IEnumerable<DocumentOutline> outline,
        SourceText source, string uri, string? container)
    {
        foreach (var node in outline)
        {
            string name = node.Symbol.ToDisplayString(SymbolDisplayFormat.ShortName);
            yield return new LspWorkspaceSymbol(name, SymbolKindNumber(EditorSymbolClassifier.GetKind(node.Symbol)),
                new LspLocation(uri, ToRange(source, node.Selection)), container);
            foreach (var child in FlatDocumentSymbols(node.Children, source, uri, name)) yield return child;
        }
    }

    private static LspCompletionItem CompletionItem(CompletionCandidate candidate)
    {
        bool keyword = candidate.Kind is null;
        int kind = candidate.Kind is { } symbolKind ? LspCompletionItemKindAdapter.ToCompletionItemKind(symbolKind)
            : SyntaxFacts.IsPrimitiveTypeKeyword(SyntaxFacts.GetKeywordKind(candidate.Name)) ? 22 : 14;
        string detail = candidate.Kind is { } category
            ? $"{candidate.Detail} · {LspCompletionItemKindAdapter.XenonKindName(category)}" : candidate.Detail;
        return new LspCompletionItem(candidate.Name, kind, detail, candidate.Name,
            (keyword ? "9_" : "0_") + candidate.Name, candidate.Name,
            candidate.Documentation is null ? null : Markup(candidate.Documentation));
    }

    public static async Task<object?> WorkspaceSymbolsAsync(WorkspaceSnapshot snapshot, string query,
        CancellationToken cancellationToken) =>
        (await DocumentLanguageServices.GetWorkspaceSymbolsAsync(snapshot, query, cancellationToken))
            .Select(entry => new LspWorkspaceSymbol(entry.Name, SymbolKindNumber(entry.EditorKind),
                ToLocation(snapshot, entry.Declaration), ContainerName(entry.QualifiedName))).ToArray();

    public static async Task<object?> DiagnosticsAsync(LanguageServerAnalysisContext context)
    {
        var services = new DocumentLanguageServices(context.Snapshot, context.Document.Id, context.CancellationToken);
        return (await services.GetDiagnosticsAsync())
            .Select(diagnostic => new LspDiagnostic(
                ToRange(diagnostic.Location.Source, diagnostic.Location.Span),
                SeverityNumber(diagnostic.Severity),
                diagnostic.Id,
                "xenon",
                diagnostic.Message,
                diagnostic.RelatedLocations.IsEmpty ? null :
                    diagnostic.RelatedLocations.Select(related =>
                        new LspDiagnosticRelatedInformation(
                            new LspLocation(DocumentUri.FromPath(related.Location.Path).AbsoluteUri,
                                ToRange(related.Location.Source, related.Location.Span)),
                            related.Message ?? diagnostic.Message)).ToArray())).ToArray();
    }

    private static LspSemanticTokens Encode(SourceText source, ClassifiedSpan[] ordered)
    {
        var data = new List<int>(ordered.Length * 5);
        int previousLine = 0, previousCharacter = 0;
        foreach (var item in ordered)
        {
            LspRange range = ToRange(source, item.Span);
            if (range.Start.Line != range.End.Line) continue;
            int deltaLine = range.Start.Line - previousLine;
            int deltaCharacter = deltaLine == 0 ? range.Start.Character - previousCharacter : range.Start.Character;
            data.Add(deltaLine); data.Add(deltaCharacter); data.Add(range.End.Character - range.Start.Character);
            data.Add((int)item.Kind);
            data.Add((int)item.Modifiers);
            previousLine = range.Start.Line; previousCharacter = range.Start.Character;
        }
        return new LspSemanticTokens(data.ToArray());
    }

    private static LspMarkupContent? Markup(SymbolDocumentation documentation)
    {
        string markdown = DocumentationMarkdown(documentation);
        return markdown.Length == 0 ? null : new LspMarkupContent("markdown", markdown);
    }

    private static string DocumentationMarkdown(SymbolDocumentation documentation)
    {
        var sections = new List<string>();
        if (documentation.Summary is { Length: > 0 } summary) sections.Add(summary);
        if (documentation.Returns is { Length: > 0 } returns) sections.Add($"**Returns:** {returns}");
        if (documentation.Remarks is { Length: > 0 } remarks) sections.Add($"**Remarks:** {remarks}");
        return string.Join("\n\n", sections);
    }

#pragma warning disable CS8524 // Only named compiler/editor values reach the wire mappings.
    private static int SeverityNumber(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => 1,
        DiagnosticSeverity.Warning => 2,
    };

    private static int SymbolKindNumber(EditorSymbolKind kind) => kind switch
    {
        EditorSymbolKind.Namespace => 3,
        EditorSymbolKind.Struct => 23,
        EditorSymbolKind.Interface or EditorSymbolKind.Template => 11,
        EditorSymbolKind.Enum => 10,
        EditorSymbolKind.EnumMember => 22,
        EditorSymbolKind.Function => 12,
        EditorSymbolKind.Method => 6,
        EditorSymbolKind.Constructor => 9,
        EditorSymbolKind.Destructor => 12,
        EditorSymbolKind.Property => 7,
        EditorSymbolKind.Indexer => 7,
        EditorSymbolKind.Field => 8,
        EditorSymbolKind.Constant => 14,
        EditorSymbolKind.Parameter or EditorSymbolKind.LocalVariable => 13,
        EditorSymbolKind.TypeParameter => 26,
        EditorSymbolKind.Type => 5,
        EditorSymbolKind.Unclassified => 19, // Object
    };
#pragma warning restore CS8524

    private static bool IsTriggerCharacter(JsonElement parameters, string character)
    {
        if (!parameters.TryGetProperty("context", out _)) return false;
        var context = RequireObject(parameters, "context");
        return context.TryGetProperty("triggerKind", out _) && RequireInt32(context, "triggerKind") == 2 &&
            context.TryGetProperty("triggerCharacter", out _) && RequireString(context, "triggerCharacter") == character;
    }

    private static string? ContainerName(string qualifiedName)
    {
        int separator = qualifiedName.LastIndexOf('.');
        return separator < 0 ? null : qualifiedName[..separator];
    }

    private static LspLocation ToLocation(TextLocation location) =>
        new(DocumentUri.FromPath(location.Path).AbsoluteUri, ToRange(location.Source, location.Span));

    private static LspLocation ToLocation(WorkspaceSnapshot snapshot, SourceReference source) =>
        new(DocumentUri.FromPath(source.Path).AbsoluteUri,
            ToRange(snapshot.GetDocument(source.DocumentId).EffectiveText, source.Span));

    private static LspRange ToRange(SourceText source, TextSpan span) =>
        LspTextCoordinates.ToRange(source, span);
}
