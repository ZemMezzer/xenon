using System.Collections.Immutable;
using System.Text.Json;
using Xenon.Compiler;
using Xenon.Compiler.Diagnostics;
using Xenon.Compiler.Semantics;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;
using Xenon.LanguageServer.Protocol;
using Xenon.LanguageServer.Text;
using Xenon.ProjectSystem;

namespace Xenon.LanguageServer;

/// <summary>Protocol translation for compiler/Workspace-owned intelligence.</summary>
internal static class LspCoreIntelligence
{
    internal static readonly string[] SemanticTokenTypes =
    [
        "namespace", "type", "interface", "enum", "enumMember", "function", "method",
        "constructor", "property", "field", "parameter", "variable", "constant",
        "typeParameter", "modifier", "keyword", "typeKeyword", "valueKeyword",
        "lifetimeOperation", "controlKeyword", "declarationKeyword", "expressionKeyword",
        "baseTypeKeyword", "literalKeyword",
    ];
    internal static readonly string[] SemanticTokenModifiers = ["declaration", "definition", "static", "readonly"];

    public static async Task<object?> HandleDocumentRequestAsync(LanguageServerAnalysisContext context,
        string method, JsonElement parameters)
    {
        LspPosition position = method is "textDocument/documentSymbol" or "textDocument/semanticTokens/full"
            ? default : ReadPosition(RequireObject(parameters, "position"));
        return method switch
        {
            "textDocument/hover" => await HoverAsync(context, position),
            "textDocument/definition" => await DefinitionAsync(context, position, typeDefinition: false),
            "textDocument/typeDefinition" => await DefinitionAsync(context, position, typeDefinition: true),
            "textDocument/references" => await ReferencesAsync(context, position,
                parameters.TryGetProperty("context", out JsonElement referenceContext) &&
                referenceContext.TryGetProperty("includeDeclaration", out JsonElement include) && include.GetBoolean()),
            "textDocument/implementation" => await ImplementationsAsync(context, position),
            "textDocument/documentSymbol" => await DocumentSymbolsAsync(context),
            "textDocument/completion" => await CompletionAsync(context, position, parameters),
            "textDocument/signatureHelp" => await SignatureHelpAsync(context, position),
            "textDocument/semanticTokens/full" => await SemanticTokensAsync(context),
            "textDocument/prepareRename" => await PrepareRenameAsync(context, position),
            "textDocument/rename" => await RenameAsync(context, position, RequireString(parameters, "newName")),
            _ => throw new JsonRpcException(LspErrorCodes.MethodNotFound, $"Method '{method}' is not supported."),
        };
    }

    public static async Task<object?> WorkspaceSymbolsAsync(WorkspaceSnapshot snapshot, string query,
        CancellationToken cancellationToken)
    {
        WorkspaceSymbolIndex index = await snapshot.GetSymbolIndexAsync(cancellationToken).ConfigureAwait(false);
        return index.Entries.Select(entry => (Entry: entry, Rank: MatchRank(entry, query)))
            .Where(item => item.Rank >= 0)
            .OrderBy(item => item.Rank).ThenBy(item => item.Entry.Name, StringComparer.Ordinal)
            .ThenBy(item => item.Entry.QualifiedName, StringComparer.Ordinal)
            .ThenBy(item => item.Entry.Id.ProjectId)
            .Select(item => new LspWorkspaceSymbol(
                item.Entry.Name,
                SymbolKindNumber(item.Entry.EditorKind),
                ToLocation(snapshot, item.Entry.Declaration),
                ContainerName(item.Entry.QualifiedName))).ToArray();
    }

    public static async Task<object?> DiagnosticsAsync(LanguageServerAnalysisContext context)
    {
        SemanticModel model = await context.Project.GetSemanticModelAsync(context.Document.Id,
            context.CancellationToken).ConfigureAwait(false);
        return model.GetDiagnostics(context.CancellationToken)
            .Where(diagnostic => diagnostic.Location.Source.FileId == context.Document.SourceFileId)
            .Select(diagnostic => new LspDiagnostic(
                ToRange(diagnostic.Location.Source, diagnostic.Location.Span),
                diagnostic.Severity == DiagnosticSeverity.Error ? 1 : 2,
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

    private static async Task<object?> HoverAsync(LanguageServerAnalysisContext context, LspPosition lspPosition)
    {
        (SemanticModel model, int position) = await ModelAndPositionAsync(context, lspPosition);
        Symbol? symbol = FindSymbol(model, context.Document.SyntaxTree, position);
        if (symbol is null)
        {
            LiteralExpressionSyntax? literal = SyntaxNavigator.DescendantNodesAndSelf(context.Document.SyntaxTree.Root)
                .OfType<LiteralExpressionSyntax>()
                .Where(candidate => candidate.LiteralToken.Kind == SyntaxKind.CharacterLiteralToken &&
                    position >= candidate.LiteralToken.Location.Span.Start &&
                    position <= candidate.LiteralToken.Location.Span.End)
                .OrderBy(candidate => candidate.LiteralToken.Location.Span.Length).FirstOrDefault();
            if (literal is not null)
            {
                TypeSymbol literalType = model.GetTypeInfo(literal, context.CancellationToken).Type;
                if (literalType is not ErrorTypeSymbol)
                    return new LspHover(
                        new LspMarkupContent("markdown", $"```xenon\n{literalType.ToDisplayString()}\n```"),
                        ToRange(context.Document.EffectiveText, literal.LiteralToken.Location.Span));
            }
            LockExpressionSyntax? @lock = SyntaxNavigator.DescendantNodesAndSelf(context.Document.SyntaxTree.Root)
                .OfType<LockExpressionSyntax>()
                .Where(candidate => position >= candidate.LockKeyword.Location.Span.Start &&
                    position <= candidate.LockKeyword.Location.Span.End)
                .OrderBy(candidate => SyntaxNavigator.GetSpan(candidate).Length).FirstOrDefault();
            if (@lock is null) return null;
            TypeSymbol type = model.GetTypeInfo(@lock, context.CancellationToken).Type;
            if (type is ErrorTypeSymbol) return null;
            return new LspHover(
                new LspMarkupContent("markdown", $"```xenon\n{type.ToDisplayString()}\n```"),
                ToRange(context.Document.EffectiveText, @lock.LockKeyword.Location.Span));
        }
        symbol = UnwrapAlias(symbol);
        string display = HoverDisplay(symbol);
        string documentation = DocumentationMarkdown(symbol.Documentation);
        string markdown = $"```xenon\n{display}\n```" +
            (documentation.Length == 0 ? string.Empty : $"\n\n{documentation}");
        return new LspHover(new LspMarkupContent("markdown", markdown),
            SymbolRangeAtPosition(model, context.Document.SyntaxTree, position));
    }

    private static async Task<object?> DefinitionAsync(LanguageServerAnalysisContext context,
        LspPosition lspPosition, bool typeDefinition)
    {
        (SemanticModel model, int position) = await ModelAndPositionAsync(context, lspPosition);
        Symbol? symbol = FindSymbol(model, context.Document.SyntaxTree, position);
        if (symbol is null) return null;
        symbol = UnwrapAlias(symbol);
        symbol = SourceNavigationTarget(symbol);
        if (typeDefinition) symbol = SemanticModel.GetAssociatedDeclaredType(symbol);
        if (symbol is null || !symbol.IsSourceDefined) return null;
        SourceReference[] workspaceDeclarations = context.Snapshot.TryGetSymbolId(symbol,
            out WorkspaceSymbolId id)
            ? (await context.Snapshot.GetSymbolIndexAsync(context.CancellationToken)
                .ConfigureAwait(false)).Entries.Where(entry => entry.Id == id)
                .Select(entry => entry.Declaration).ToArray()
            : [];
        IEnumerable<LspLocation> locations = workspaceDeclarations.Length == 0
            ? symbol.DeclaringSyntaxReferences.Select(reference => ToLocation(reference.Location))
            : workspaceDeclarations.Select(reference => ToLocation(context.Snapshot, reference));
        return locations.DistinctBy(location => (location.Uri, location.Range)).ToArray();
    }

    private static async Task<object?> ReferencesAsync(LanguageServerAnalysisContext context,
        LspPosition lspPosition, bool includeDeclaration)
    {
        (SemanticModel model, int position) = await ModelAndPositionAsync(context, lspPosition);
        Symbol? symbol = FindSymbol(model, context.Document.SyntaxTree, position);
        if (symbol is null) return Array.Empty<LspLocation>();
        symbol = SourceNavigationTarget(UnwrapAlias(symbol));
        if (!context.Snapshot.TryGetSymbolId(symbol, out WorkspaceSymbolId id))
            return Array.Empty<LspLocation>();
        WorkspaceReferenceIndex index = await context.Snapshot.GetReferenceIndexAsync(context.CancellationToken)
            .ConfigureAwait(false);
        IEnumerable<LspLocation> locations = index.FindReferences(id)
            .Select(entry => ToLocation(context.Snapshot, entry.Source));
        if (includeDeclaration)
            locations = locations.Concat(symbol.DeclaringSyntaxReferences.Select(reference => ToLocation(reference.Location)));
        return locations.DistinctBy(location => (location.Uri, location.Range))
            .OrderBy(location => location.Uri, StringComparer.Ordinal)
            .ThenBy(location => location.Range.Start.Line).ThenBy(location => location.Range.Start.Character).ToArray();
    }

    private static async Task<object?> ImplementationsAsync(LanguageServerAnalysisContext context,
        LspPosition lspPosition)
    {
        (SemanticModel model, int position) = await ModelAndPositionAsync(context, lspPosition);
        Symbol? symbol = FindSymbol(model, context.Document.SyntaxTree, position);
        if (symbol is null) return Array.Empty<LspLocation>();
        symbol = GetImplementationTarget(UnwrapAlias(symbol));
        if (!context.Snapshot.TryGetSymbolId(symbol, out WorkspaceSymbolId id))
            return Array.Empty<LspLocation>();

        if (symbol is DeclaredTypeSymbol)
        {
            WorkspaceTypeRelationshipIndex typeIndex = await context.Snapshot
                .GetTypeRelationshipIndexAsync(context.CancellationToken).ConfigureAwait(false);
            return typeIndex.FindTransitive(id)
                .Select(entry => ToLocation(context.Snapshot, entry.DerivedDeclaration))
                .DistinctBy(location => (location.Uri, location.Range)).ToArray();
        }

        WorkspaceMemberRelationshipIndex memberIndex = await context.Snapshot
            .GetMemberRelationshipIndexAsync(context.CancellationToken).ConfigureAwait(false);
        WorkspaceSymbolIndex symbolIndex = await context.Snapshot
            .GetSymbolIndexAsync(context.CancellationToken).ConfigureAwait(false);
        HashSet<WorkspaceSymbolId> implementations = memberIndex.FindImplementations(id).ToHashSet();
        return symbolIndex.Entries.Where(entry => implementations.Contains(entry.Id))
            .Select(entry => ToLocation(context.Snapshot, entry.Declaration))
            .DistinctBy(location => (location.Uri, location.Range)).ToArray();
    }

    private static async Task<object?> DocumentSymbolsAsync(LanguageServerAnalysisContext context)
    {
        SemanticModel model = await context.Project.GetSemanticModelAsync(context.Document.Id,
            context.CancellationToken).ConfigureAwait(false);
        Symbol[] symbols = model.GetDeclaredSymbols(context.CancellationToken)
            .Where(symbol => EditorSymbolClassifier.IsEditorVisible(symbol) &&
                symbol is not LocalVariableSymbol and not ParameterSymbol &&
                symbol.DeclaringSyntaxReferences.Any(reference =>
                    reference.Source.FileId == context.Document.SourceFileId))
            .ToArray();
        var nodes = new Dictionary<Symbol, LspDocumentSymbol>(ReferenceEqualityComparer.Instance);
        foreach (Symbol symbol in symbols)
        {
            SyntaxReference declaration = symbol.DeclaringSyntaxReferences.First(reference =>
                reference.Source.FileId == context.Document.SourceFileId);
            nodes[symbol] = new LspDocumentSymbol
            {
                Name = symbol.ToDisplayString(SymbolDisplayFormat.ShortName),
                Detail = symbol.ToDisplayString(SymbolDisplayFormat.Signature),
                Kind = SymbolKindNumber(EditorSymbolClassifier.GetKind(symbol)),
                Range = ToRange(declaration.Source, symbol is NamespaceSymbol
                    ? TextSpan.FromBounds(SyntaxNavigator.GetSpan(declaration.Declaration).Start,
                        declaration.Source.Length)
                    : SyntaxNavigator.GetSpan(declaration.Declaration)),
                SelectionRange = ToRange(declaration.Source, declaration.Span),
            };
        }
        var roots = new List<LspDocumentSymbol>();
        foreach (Symbol symbol in symbols)
        {
            LspDocumentSymbol node = nodes[symbol];
            if (symbol.ContainingSymbol is { } parent && nodes.TryGetValue(parent, out LspDocumentSymbol? parentNode))
            {
                parentNode.Children ??= [];
                parentNode.Children.Add(node);
            }
            else roots.Add(node);
        }
        Sort(roots);
        return roots;

        static void Sort(List<LspDocumentSymbol> items)
        {
            items.Sort((left, right) => Compare(left.SelectionRange.Start, right.SelectionRange.Start));
            foreach (LspDocumentSymbol item in items)
                if (item.Children is not null) Sort(item.Children);
        }
    }

    private static async Task<object?> CompletionAsync(LanguageServerAnalysisContext context,
        LspPosition lspPosition, JsonElement parameters)
    {
        (SemanticModel model, int position) = await ModelAndPositionAsync(context, lspPosition);
        if (IsTriggerCharacter(parameters, ">") &&
            (position < 2 || context.Document.EffectiveText[position - 2] != '-' ||
             context.Document.EffectiveText[position - 1] != '>'))
            return new LspCompletionList(false, []);
        MemberAccessExpressionSyntax? access = SyntaxNavigator.DescendantNodesAndSelf(context.Document.SyntaxTree.Root)
            .OfType<MemberAccessExpressionSyntax>()
            .Where(candidate => candidate.OperatorToken.Location.Span.End <= position &&
                position <= Math.Max(candidate.MemberToken.Location.Span.End, candidate.OperatorToken.Location.Span.End + 1))
            .OrderByDescending(candidate => candidate.OperatorToken.Location.Span.Start).FirstOrDefault();
        IEnumerable<Symbol> symbols = access is null
            ? model.GetCompletionSymbols(context.Document.SyntaxTree, position, context.CancellationToken)
            : model.GetCompletionSymbols(access, position, context.CancellationToken);
        bool instanceCompletion = access is not null && model.GetCompletionReceiver(access.Receiver, context.CancellationToken).Kind == CompletionReceiverKind.Value;
        var items = symbols.Where(EditorSymbolClassifier.IsEditorVisible).Where(symbol => symbol.Kind != SymbolKind.Error)
            .Where(symbol => symbol is not FunctionSymbol { AllocationOperation: not AllocationOperation.None })
            .DistinctBy(symbol => (symbol.Name, EditorSymbolClassifier.GetKind(symbol),
                symbol.ToDisplayString(SymbolDisplayFormat.Signature)))
            .Select(symbol => CompletionItem(symbol, instanceCompletion)).ToList();
        if (access is null)
            items.AddRange(SyntaxFacts.GetEditorKeywordTexts().Select(keyword =>
                new LspCompletionItem(keyword, KeywordCompletionKind(keyword),
                    KeywordCompletionDetail(keyword), keyword, "9_" + keyword, keyword)));
        return new LspCompletionList(false, items.ToArray());
    }

    private static async Task<object?> SignatureHelpAsync(LanguageServerAnalysisContext context,
        LspPosition lspPosition)
    {
        (SemanticModel model, int position) = await ModelAndPositionAsync(context, lspPosition);
        SyntaxNode? call = SyntaxNavigator.DescendantNodesAndSelf(context.Document.SyntaxTree.Root)
            .Where(node => node is CallExpressionSyntax or NewExpressionSyntax or IndexExpressionSyntax or
                ConstructorDeclarationSyntax { BaseKeyword: not null, BaseOpenParenthesisToken: not null })
            .Where(node => CallStart(node) <= position && position <= CallEnd(node))
            .OrderBy(node => SyntaxNavigator.GetSpan(node).Length).FirstOrDefault();
        if (call is null) return null;
        SymbolInfo info;
        IEnumerable<Symbol?> available;
        if (call is ConstructorDeclarationSyntax initializer)
        {
            info = model.GetSymbolInfoAtPosition(context.Document.SyntaxTree,
                initializer.BaseKeyword!.Location.Span.Start, context.CancellationToken);
            FunctionSymbol? declaration = model.GetDeclaredSymbol(initializer,
                context.CancellationToken) as FunctionSymbol;
            StructTypeSymbol? candidateType = initializer.HasThisInitializer
                ? declaration?.ContainingStruct
                : declaration?.ContainingStruct?.BaseType;
            available = new[] { info.Symbol }.Concat(candidateType?.Constructors
                .Where(candidate => !ReferenceEquals(candidate, declaration)).Cast<Symbol?>() ?? []);
        }
        else
        {
            info = model.GetSymbolInfo(call, context.CancellationToken);
            available = new[] { info.Symbol }.Concat(info.CandidateSymbols);
        }
        var seenCandidates = new HashSet<Symbol>(ReferenceEqualityComparer.Instance);
        Symbol[] candidates = available.OfType<Symbol>()
            .Where(EditorSymbolClassifier.IsEditorVisible)
            .Where(symbol => symbol is FunctionSymbol or IndexerSymbol or InterfaceIndexerSymbol or
                SyntheticMemberSymbol { MemberKind: SyntheticMemberKind.Method })
            .Where(seenCandidates.Add).ToArray();
        if (candidates.Length == 0) return null;
        int activeParameter = Commas(call).Count(token => token.Location.Span.Start < position);
        LspSignatureInformation[] signatures = candidates.Select(candidate =>
            new LspSignatureInformation(candidate.ToDisplayString(SymbolDisplayFormat.Signature),
                Parameters(candidate).Select(parameter => new LspParameterInformation(
                    parameter.ToDisplayString(SymbolDisplayFormat.Signature),
                    ParameterDocumentation(candidate, parameter))).ToArray(),
                Markup(candidate.Documentation))).ToArray();
        int maxParameter = signatures.Max(signature => signature.Parameters.Length);
        int activeSignature = info.Symbol is null ? 0 : Array.FindIndex(candidates,
            candidate => ReferenceEquals(candidate, info.Symbol));
        if (activeSignature < 0) activeSignature = 0;
        return new LspSignatureHelp(signatures, activeSignature,
            maxParameter == 0 ? 0 : Math.Min(activeParameter, maxParameter - 1));
    }

    private static async Task<object?> SemanticTokensAsync(LanguageServerAnalysisContext context)
    {
        SemanticModel model = await context.Project.GetSemanticModelAsync(context.Document.Id,
            context.CancellationToken).ConfigureAwait(false);
        var tokens = new List<(TextSpan Span, int Type, int Modifiers, int Priority)>();
        foreach (Symbol symbol in model.GetDeclaredSymbols(context.CancellationToken)
                     .Where(EditorSymbolClassifier.IsEditorVisible))
            foreach (TextLocation location in symbol.Locations.Where(location =>
                         location.Source.FileId == context.Document.SourceFileId))
            {
                int type = SemanticTokenType(symbol, declaration: true);
                if (type >= 0)
                    tokens.Add((location.Span, type, SemanticModifiers(symbol, declaration: true), 2));
            }
        foreach (ResolvedSymbolReference reference in model.GetResolvedReferences(context.CancellationToken))
            if (EditorSymbolClassifier.IsEditorVisible(reference.Symbol) &&
                reference.Location.Source.FileId == context.Document.SourceFileId)
            {
                int type = reference.Kind == ResolvedReferenceKind.ExtensionCall
                    ? SemanticTokenType(EditorSymbolKind.Method)
                    : SemanticTokenType(reference.Symbol, declaration: false);
                if (type >= 0)
                    tokens.Add((reference.Location.Span, type,
                        SemanticModifiers(reference.Symbol, declaration: false),
                        reference.Symbol is FunctionSymbol { FunctionKind: FunctionKind.Constructor } ? 4 : 1));
            }
        AddLanguageTokens(context.Document.SyntaxTree, tokens);
        var ordered = tokens.Where(item => item.Span.Length > 0)
            .GroupBy(item => item.Span).Select(group => group.OrderByDescending(item => item.Priority).First())
            .OrderBy(item => item.Span.Start).ToArray();
        var data = new List<int>(ordered.Length * 5);
        int previousLine = 0, previousCharacter = 0;
        foreach (var item in ordered)
        {
            LspRange range = ToRange(context.Document.EffectiveText, item.Span);
            if (range.Start.Line != range.End.Line) continue;
            int deltaLine = range.Start.Line - previousLine;
            int deltaCharacter = deltaLine == 0 ? range.Start.Character - previousCharacter : range.Start.Character;
            data.Add(deltaLine); data.Add(deltaCharacter); data.Add(range.End.Character - range.Start.Character);
            data.Add(item.Type);
            data.Add(item.Modifiers);
            previousLine = range.Start.Line; previousCharacter = range.Start.Character;
        }
        return new LspSemanticTokens(data.ToArray());
    }

    private static void AddLanguageTokens(SyntaxTree tree,
        List<(TextSpan Span, int Type, int Modifiers, int Priority)> tokens)
    {
        // The declaration map stores the innermost namespace for this syntax
        // node. Every identifier in its qualified name is still a namespace.
        foreach (SyntaxToken part in tree.Root.Namespace.NameParts)
            tokens.Add((part.Location.Span, 0, 1, 3));

        foreach (SyntaxToken token in tree.Tokens)
        {
            int type = LanguageTokenType(token.Kind);
            if (type >= 0)
                tokens.Add((token.Location.Span, type, 0, 3));
        }

        foreach (SyntaxNode node in SyntaxNavigator.DescendantNodesAndSelf(tree.Root))
        {
            if (node is ParameterSyntax { ThisKeyword: { } modifier })
                tokens.Add((modifier.Location.Span, 14, 0, 4));
            else if (node is CallExpressionSyntax { TypeArguments: null, Target: NameExpressionSyntax name } &&
                name.IdentifierToken.Text is "malloc" or "calloc" or "delete" or "destruct" or "resolve" or "reject")
                tokens.Add((name.IdentifierToken.Location.Span, 18, 0, 3));
        }
    }

    private static int LanguageTokenType(SyntaxKind kind) => kind switch
    {
        SyntaxKind.VoidKeyword or SyntaxKind.BoolKeyword or SyntaxKind.ByteKeyword or
            SyntaxKind.CharKeyword or
            SyntaxKind.SByteKeyword or SyntaxKind.ShortKeyword or SyntaxKind.UShortKeyword or
            SyntaxKind.IntKeyword or SyntaxKind.UIntKeyword or SyntaxKind.LongKeyword or
            SyntaxKind.ULongKeyword or SyntaxKind.FloatKeyword or SyntaxKind.DoubleKeyword or
            SyntaxKind.NIntKeyword or SyntaxKind.NUIntKeyword or SyntaxKind.CLongKeyword or
            SyntaxKind.CULongKeyword => 22,
        SyntaxKind.ConstKeyword or SyntaxKind.ReadonlyKeyword or SyntaxKind.StaticKeyword or SyntaxKind.ThreadLocalKeyword or
            SyntaxKind.VirtualKeyword or SyntaxKind.OverrideKeyword or SyntaxKind.AbstractKeyword or
            SyntaxKind.ExternKeyword or SyntaxKind.ExportKeyword or SyntaxKind.PublicKeyword or
            SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword or
            SyntaxKind.SealedKeyword or SyntaxKind.OperatorKeyword or SyntaxKind.AsyncKeyword => 14,
        SyntaxKind.UniqueKeyword or SyntaxKind.SharedKeyword or SyntaxKind.WeakKeyword or
            SyntaxKind.StorageKeyword or SyntaxKind.PinKeyword or SyntaxKind.AtomicKeyword or
            SyntaxKind.FunctionKeyword => 16,
        SyntaxKind.NewKeyword or SyntaxKind.MoveKeyword or SyntaxKind.LockKeyword or SyntaxKind.AwaitKeyword => 17,
        SyntaxKind.FreeKeyword => 18,
        SyntaxKind.SwitchKeyword or SyntaxKind.CaseKeyword or SyntaxKind.DefaultKeyword or
            SyntaxKind.IfKeyword or SyntaxKind.ElseKeyword or SyntaxKind.WhileKeyword or SyntaxKind.DoKeyword or
            SyntaxKind.ForKeyword or SyntaxKind.BreakKeyword or SyntaxKind.ContinueKeyword or
            SyntaxKind.ReturnKeyword => 19,
        SyntaxKind.UsingKeyword or SyntaxKind.NamespaceKeyword or SyntaxKind.StructKeyword or SyntaxKind.AllocatorKeyword or
            SyntaxKind.InterfaceKeyword or SyntaxKind.TemplateKeyword or SyntaxKind.WhereKeyword or
            SyntaxKind.EnumKeyword or SyntaxKind.VarKeyword => 20,
        SyntaxKind.GetKeyword or SyntaxKind.SetKeyword or SyntaxKind.BaseKeyword or
            SyntaxKind.ThisKeyword or SyntaxKind.SizeOfKeyword or SyntaxKind.AlignOfKeyword or
            SyntaxKind.OffsetOfKeyword or SyntaxKind.CastKeyword or SyntaxKind.BitCastKeyword => 21,
        SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword or SyntaxKind.NullKeyword or
            SyntaxKind.CharacterLiteralToken => 23,
        _ when SyntaxFacts.IsKeyword(kind) => 15,
        _ => -1,
    };

    private static int KeywordCompletionKind(string keyword) =>
        SyntaxFacts.IsPrimitiveTypeKeyword(SyntaxFacts.GetKeywordKind(keyword)) ? 22 : 14;

    private static string KeywordCompletionDetail(string keyword)
    {
        if (SyntaxFacts.IsPrimitiveTypeKeyword(SyntaxFacts.GetKeywordKind(keyword)))
            return "primitive type";
        return keyword switch
        {
            "var" => "local variable type inference",
            "allocator" => "allocator declaration",
            "unique" or "shared" or "weak" or "storage" or "pin" or "atomic" or "function" =>
                "type-forming keyword",
            "new" or "move" or "lock" or "await" => "value-forming keyword",
            "async" => "function completion modifier",
            "resolve" or "reject" => "completion operator",
            "malloc" or "calloc" or "free" or "delete" or "destruct" => "lifetime operation keyword",
            "true" or "false" or "null" => "literal keyword",
            _ => "keyword",
        };
    }

    private static async Task<object?> PrepareRenameAsync(LanguageServerAnalysisContext context,
        LspPosition lspPosition)
    {
        (SemanticModel model, int position) = await ModelAndPositionAsync(context, lspPosition);
        Symbol? symbol = FindSymbol(model, context.Document.SyntaxTree, position);
        symbol = GetRenameTarget(symbol);
        EnsureRenameable(symbol);
        return new LspPrepareRename(
            SymbolRangeAtPosition(model, context.Document.SyntaxTree, position), symbol!.Name);
    }

    private static async Task<object?> RenameAsync(LanguageServerAnalysisContext context,
        LspPosition lspPosition, string newName)
    {
        if (!IsIdentifier(newName)) throw InvalidParams($"'{newName}' is not a valid Xenon identifier.");
        (SemanticModel model, int position) = await ModelAndPositionAsync(context, lspPosition);
        Symbol? symbol = FindSymbol(model, context.Document.SyntaxTree, position);
        symbol = GetRenameTarget(symbol);
        EnsureRenameable(symbol);
        Symbol target = symbol!;
        if (string.Equals(target.Name, newName, StringComparison.Ordinal))
            return new LspWorkspaceEdit(new Dictionary<string, LspTextEdit[]>(StringComparer.Ordinal));
        if (!context.Snapshot.TryGetSymbolId(target, out WorkspaceSymbolId id))
            throw InvalidParams("The symbol has no editable Workspace identity.");
        WorkspaceSymbolIndex symbols = await context.Snapshot.GetSymbolIndexAsync(context.CancellationToken)
            .ConfigureAwait(false);
        WorkspaceMemberRelationshipIndex relationships = await context.Snapshot
            .GetMemberRelationshipIndexAsync(context.CancellationToken).ConfigureAwait(false);
        var family = new HashSet<WorkspaceSymbolId>();
        var pending = new Queue<WorkspaceSymbolId>();
        bool targetIsIndexed = symbols.Entries.Any(entry => entry.Id == id);
        if (!targetIsIndexed) family.Add(id);
        pending.Enqueue(id);
        while (pending.TryDequeue(out WorkspaceSymbolId current))
        {
            if (!symbols.Entries.Any(entry => entry.Id == current)) continue;
            SharedPhysicalDeclarationGroup shared = symbols.GetSharedPhysicalDeclarationGroup(current);
            if (!shared.IsCompatible)
                throw InvalidParams("The physical declaration has incompatible semantic identities across projects.");
            foreach (WorkspaceSymbolId related in shared.Entries.Select(entry => entry.Id)
                         .Concat(relationships.GetFamily(current)))
                if (family.Add(related)) pending.Enqueue(related);
        }
        if (relationships.HasNonEditableMember(family) || family.Select(member =>
                symbols.Entries.SingleOrDefault(entry => entry.Id == member))
                .OfType<SymbolIndexEntry>().Any(entry => !entry.CanRename))
            throw InvalidParams("The complete semantic member family is not safely editable.");
        if (model.HasRenameConflict(target, newName, context.CancellationToken) ||
            await context.Snapshot.HasRenameConflictAsync(family, newName, context.CancellationToken)
                .ConfigureAwait(false))
            throw InvalidParams($"Renaming to '{newName}' would create a duplicate declaration.");
        WorkspaceReferenceIndex index = await context.Snapshot.GetReferenceIndexAsync(context.CancellationToken)
            .ConfigureAwait(false);
        ReferenceIndexEntry[] familyReferences = index.Entries.Where(entry => family.Contains(entry.Target)).ToArray();
        var familyPhysicalReferences = familyReferences.Select(entry => PhysicalKey(entry.Source)).ToHashSet();
        if (index.Entries.Any(entry => familyPhysicalReferences.Contains(PhysicalKey(entry.Source)) &&
                !family.Contains(entry.Target) && !IsOwnedConstructor(entry.Target)))
            throw InvalidParams("A shared physical reference has incompatible semantic targets across projects.");

        var occurrences = familyReferences.Select(entry => entry.Source).ToList();
        foreach (WorkspaceSymbolId member in family)
        {
            SymbolIndexEntry? declaration = symbols.Entries.SingleOrDefault(entry => entry.Id == member);
            if (declaration is null)
            {
                if (member != id || context.Snapshot.GetDeclaration(target) is not { } directDeclaration)
                    throw InvalidParams("The complete semantic member family is not safely editable.");
                if (context.Snapshot.Documents.Count(document => document.PhysicalPath is not null &&
                        string.Equals(DocumentUri.FromPath(document.PhysicalPath).AbsoluteUri,
                            DocumentUri.FromPath(directDeclaration.Path).AbsoluteUri,
                            StringComparison.Ordinal)) > 1)
                    throw InvalidParams("A shared physical declaration cannot be proven semantically compatible.");
                occurrences.Add(directDeclaration);
                continue;
            }
            occurrences.Add(declaration.Declaration);
            if (declaration.EditorKind == EditorSymbolKind.Struct)
                occurrences.AddRange(symbols.FindMembers(member).Where(entry =>
                        entry.FunctionKind is FunctionKind.Constructor or FunctionKind.Destructor ||
                        entry.AllocationOperation != AllocationOperation.None)
                    .Select(entry => entry.Declaration));
        }

        SourceReference[] normalized = occurrences
            .GroupBy(PhysicalKey)
            .Select(group => group.First()).ToArray();
        foreach (IGrouping<string, SourceReference> document in normalized.GroupBy(item =>
                     DocumentUri.FromPath(item.Path).AbsoluteUri, StringComparer.Ordinal))
        {
            SourceReference[] ordered = document.OrderBy(item => item.Span.Start)
                .ThenBy(item => item.Span.Length).ToArray();
            for (int positionIndex = 1; positionIndex < ordered.Length; positionIndex++)
                if (ordered[positionIndex - 1].Span.End > ordered[positionIndex].Span.Start)
                    throw InvalidParams("Rename would create conflicting overlapping physical edits.");
        }
        var changes = normalized
            .GroupBy(item => DocumentUri.FromPath(item.Path).AbsoluteUri, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => group.OrderByDescending(item => item.Span.Start)
                    .Select(item => new LspTextEdit(ToRange(context.Snapshot.GetDocument(item.DocumentId).EffectiveText,
                        item.Span), newName)).ToArray(), StringComparer.Ordinal);
        return new LspWorkspaceEdit(changes);

        static (string Uri, TextSpan Span) PhysicalKey(SourceReference source) =>
            (DocumentUri.FromPath(source.Path).AbsoluteUri, source.Span);

        bool IsOwnedConstructor(WorkspaceSymbolId candidate) => symbols.Entries
            .SingleOrDefault(entry => entry.Id == candidate) is
            { FunctionKind: FunctionKind.Constructor, ContainingSymbolId: { } owner } && family.Contains(owner);
    }

    private static void EnsureRenameable(Symbol? symbol)
    {
        if (symbol is null) throw InvalidParams("No resolved symbol exists at the requested position.");
        if (symbol is AliasSymbol)
            throw InvalidParams("Using-alias rename is not supported because references bind to the target symbol.");
        if (symbol is NamespaceSymbol)
            throw InvalidParams("Namespace rename is not supported as one namespace may have multiple declarations.");
        if (!EditorSymbolClassifier.CanRename(symbol))
            throw InvalidParams("The symbol has no safe user-editable identifier.");
    }

    private static Symbol? GetRenameTarget(Symbol? symbol) => symbol is FunctionSymbol
        { AllocationOperation: not AllocationOperation.None, ContainingType: not null } allocation
        ? allocation.ContainingType : symbol is FunctionSymbol
        { FunctionKind: FunctionKind.Constructor or FunctionKind.Destructor, ContainingType: not null } function
        ? function.ContainingType : symbol;

    private static async Task<(SemanticModel Model, int Position)> ModelAndPositionAsync(
        LanguageServerAnalysisContext context, LspPosition lspPosition)
    {
        int position;
        try { position = LspTextCoordinates.ToOffset(context.Document.EffectiveText, lspPosition); }
        catch (ArgumentOutOfRangeException exception) { throw InvalidParams(exception.Message); }
        SemanticModel model = await context.Project.GetSemanticModelAsync(context.Document.Id,
            context.CancellationToken).ConfigureAwait(false);
        return (model, position);
    }

    private static Symbol? FindSymbol(SemanticModel model, SyntaxTree tree, int position)
    {
        SymbolInfo info = model.GetSymbolInfoAtPosition(tree, position);
        if (info.Symbol is null && position > 0) info = model.GetSymbolInfoAtPosition(tree, position - 1);
        return info.Symbol is { } symbol && EditorSymbolClassifier.IsEditorVisible(symbol) ? symbol : null;
    }

    private static Symbol UnwrapAlias(Symbol symbol) => symbol is AliasSymbol alias ? alias.Target : symbol;

    private static Symbol SourceNavigationTarget(Symbol symbol) => symbol switch
    {
        FunctionSymbol { OriginalDefinition: not null } function => function.OriginalDefinition,
        StructTypeSymbol { GenericDefinition: not null } structure => structure.GenericDefinition,
        FieldSymbol { GenericDefinition: not null } field => field.GenericDefinition,
        PropertySymbol { GenericDefinition: not null } property => property.GenericDefinition,
        IndexerSymbol { GenericDefinition: not null } indexer => indexer.GenericDefinition,
        ConstantSymbol { GenericDefinition: not null } constant => constant.GenericDefinition,
        _ => symbol,
    };

    private static Symbol GetImplementationTarget(Symbol symbol) => symbol switch
    {
        FunctionSymbol { ContainingProperty: not null } function => function.ContainingProperty,
        FunctionSymbol { ContainingInterfaceProperty: not null } function =>
            function.ContainingInterfaceProperty,
        _ => symbol,
    };

    private static string HoverDisplay(Symbol symbol)
    {
        string display = symbol.ToDisplayString(SymbolDisplayFormat.Declaration);
        if (symbol is StructTypeSymbol structure)
        {
            var bases = new[] { structure.BaseType?.ToDisplayString(TypeDisplayFormat.FullyQualified) }
                .OfType<string>().Concat(structure.Interfaces.Select(item =>
                    item.ToDisplayString(TypeDisplayFormat.FullyQualified))).ToArray();
            if (bases.Length > 0) display += " : " + string.Join(", ", bases);
        }
        else if (symbol is InterfaceTypeSymbol @interface && !@interface.BaseInterfaces.IsEmpty)
            display += " : " + string.Join(", ", @interface.BaseInterfaces.Select(item =>
                item.ToDisplayString(TypeDisplayFormat.FullyQualified)));
        else if (symbol is ConstantSymbol { HasValue: true } constant)
            display += $" = {constant.Value ?? "null"}";
        else if (symbol is FieldSymbol { ConstantValue: not null } field)
            display += $" = {field.ConstantValue}";
        return display;
    }

    private static LspRange? SymbolRangeAtPosition(SemanticModel model, SyntaxTree tree, int position)
    {
        SyntaxToken? token = tree.Tokens.Where(candidate => position >= candidate.Location.Span.Start &&
            position <= candidate.Location.Span.End).OrderBy(candidate => candidate.Location.Span.Length).FirstOrDefault();
        return token is null ? null : ToRange(tree.Source, token.Location.Span);
    }

    private static LspCompletionItem CompletionItem(Symbol symbol, bool instanceCompletion)
    {
        EditorSymbolKind kind = instanceCompletion && symbol is FunctionSymbol { IsExtension: true }
            ? EditorSymbolKind.Method : EditorSymbolClassifier.GetKind(symbol);
        return new LspCompletionItem(
            symbol.Name,
            LspCompletionItemKindAdapter.ToCompletionItemKind(kind),
            $"{symbol.ToDisplayString(SymbolDisplayFormat.Signature)} Р’В· " +
                LspCompletionItemKindAdapter.XenonKindName(kind),
            symbol.Name,
            "0_" + symbol.Name,
            symbol.Name,
            Markup(symbol.Documentation));
    }

    private static LspMarkupContent? ParameterDocumentation(Symbol owner, ParameterSymbol parameter)
    {
        string? text = owner.Documentation.Parameters.GetValueOrDefault(parameter.Name) ??
            parameter.Documentation.Summary;
        return string.IsNullOrWhiteSpace(text) ? null : new LspMarkupContent("markdown", text);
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
        _ => 5,
    };

    private static int SemanticTokenType(EditorSymbolKind kind) => kind switch
    {
        EditorSymbolKind.Namespace => 0,
        EditorSymbolKind.Type or EditorSymbolKind.Struct => 1,
        EditorSymbolKind.Interface or EditorSymbolKind.Template => 2,
        EditorSymbolKind.Enum => 3,
        EditorSymbolKind.EnumMember => 4,
        EditorSymbolKind.Function => 5,
        EditorSymbolKind.Method => 6,
        // Constructors are spelled with their containing type's name and should
        // therefore receive the same editor color as that type.
        EditorSymbolKind.Constructor or EditorSymbolKind.Destructor => 1,
        EditorSymbolKind.Property => 8,
        EditorSymbolKind.Indexer => 8,
        EditorSymbolKind.Field => 9,
        EditorSymbolKind.Parameter => 10,
        EditorSymbolKind.LocalVariable => 11,
        EditorSymbolKind.Constant => 12,
        EditorSymbolKind.TypeParameter => 13,
        _ => -1,
    };

    private static int SemanticTokenType(Symbol symbol, bool declaration)
    {
        if (declaration && symbol is IndexerSymbol or InterfaceIndexerSymbol)
            return 14;
        if (IsImplicitSetterValue(symbol))
            return 14;
        return SemanticTokenType(EditorSymbolClassifier.GetKind(symbol));
    }

    private static bool IsImplicitSetterValue(Symbol symbol)
    {
        if (symbol is not ParameterSymbol
            {
                Name: "value",
                IsSourceDefined: false,
                ContainingSymbol: FunctionSymbol accessor,
            })
            return false;
        return accessor.AccessorKind == AccessorKind.Setter;
    }

    private static int SemanticModifiers(Symbol symbol, bool declaration)
    {
        int value = declaration ? 1 : 0;
        if (declaration && symbol.IsDefinition) value |= 2;
        if (symbol is FieldSymbol { IsStatic: true } or FunctionSymbol { IsStatic: true }) value |= 4;
        if (symbol is VariableSymbol { IsReadonly: true } or FieldSymbol { IsReadonly: true } or
            FunctionSymbol { IsReadonly: true }) value |= 8;
        return value;
    }

    private static IEnumerable<ParameterSymbol> Parameters(Symbol symbol) => symbol switch
    {
        FunctionSymbol function => function.Parameters,
        IndexerSymbol indexer => indexer.Parameters,
        InterfaceIndexerSymbol indexer => indexer.Parameters,
        SyntheticMemberSymbol member => member.Parameters,
        _ => [],
    };

    private static bool IsTriggerCharacter(JsonElement parameters, string character) =>
        parameters.TryGetProperty("context", out JsonElement context) &&
        context.TryGetProperty("triggerKind", out JsonElement kind) && kind.GetInt32() == 2 &&
        context.TryGetProperty("triggerCharacter", out JsonElement trigger) &&
        trigger.GetString() == character;

    private static IEnumerable<SyntaxToken> Commas(SyntaxNode node) => node switch
    {
        CallExpressionSyntax call => call.CommaTokens,
        NewExpressionSyntax creation => creation.CommaTokens,
        IndexExpressionSyntax index => index.CommaTokens,
        ConstructorDeclarationSyntax constructor => constructor.BaseCommaTokens,
        _ => [],
    };

    private static int CallStart(SyntaxNode node) => node switch
    {
        CallExpressionSyntax call => call.OpenParenthesisToken.Location.Span.End,
        NewExpressionSyntax creation => creation.OpenDelimiterToken.Location.Span.End,
        IndexExpressionSyntax index => index.OpenBracketToken.Location.Span.End,
        ConstructorDeclarationSyntax { BaseOpenParenthesisToken: { } open } => open.Location.Span.End,
        _ => int.MaxValue,
    };

    private static int CallEnd(SyntaxNode node) => node switch
    {
        CallExpressionSyntax call => call.CloseParenthesisToken.Location.Span.Start,
        NewExpressionSyntax creation => creation.CloseDelimiterToken.Location.Span.Start,
        IndexExpressionSyntax index => index.CloseBracketToken.Location.Span.Start,
        ConstructorDeclarationSyntax { BaseCloseParenthesisToken: { } close } =>
            close.Location.Span.Start,
        _ => -1,
    };

    private static int MatchRank(SymbolIndexEntry entry, string query)
    {
        if (string.IsNullOrEmpty(query)) return 2;
        if (entry.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ||
            entry.QualifiedName.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 0;
        if (entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            entry.QualifiedName.Contains(query, StringComparison.OrdinalIgnoreCase)) return 1;
        return -1;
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

    private static int Compare(LspPosition left, LspPosition right) =>
        left.Line != right.Line ? left.Line.CompareTo(right.Line) : left.Character.CompareTo(right.Character);

    private static bool IsIdentifier(string text) =>
        !SyntaxFacts.IsReservedIdentifier(text) && ConditionalCompilationOptions.IsIdentifier(text) &&
        SyntaxFacts.GetKeywordKind(text) == SyntaxKind.IdentifierToken;

    private static JsonElement RequireObject(JsonElement value, string name) =>
        value.TryGetProperty(name, out JsonElement property) && property.ValueKind == JsonValueKind.Object
            ? property : throw InvalidParams($"'{name}' must be an object.");

    private static string RequireString(JsonElement value, string name) =>
        value.TryGetProperty(name, out JsonElement property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()! : throw InvalidParams($"'{name}' must be a string.");

    private static LspPosition ReadPosition(JsonElement value) => new(
        value.GetProperty("line").GetInt32(), value.GetProperty("character").GetInt32());

    private static JsonRpcException InvalidParams(string message) => new(LspErrorCodes.InvalidParams, message);
}
