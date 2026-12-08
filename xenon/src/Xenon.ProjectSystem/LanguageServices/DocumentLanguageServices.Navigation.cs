using Xenon.Compiler.Semantics;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;

namespace Xenon.ProjectSystem.LanguageServices;

public sealed partial class DocumentLanguageServices
{
    public async Task<TextLocation[]?> GetDefinitionAsync(int position, bool typeDefinition = false)
    {
        SemanticModel model = await GetModelAsync().ConfigureAwait(false);
        Symbol? symbol = GetOccurrence(model, position)?.Symbol;
        if (symbol is not null) symbol = UnwrapAlias(symbol);
        if (typeDefinition)
        {
            // Await selects a protocol operator returning bool, but the value at the
            // await site has the type written through that operator's storage slot.
            var node = GetNodeAtPosition(position, node => node is ExpressionSyntax expression &&
                SyntaxNavigator.GetExpressionToken(expression).Location.Span is var span &&
                span.Start <= position && position < span.End) as ExpressionSyntax;
            DeclaredTypeSymbol? result = node is null ? null :
                SemanticModel.GetAssociatedDeclaredType(model.GetTypeInfo(node, CancellationToken).Type);
            if (result is null && symbol is VariableSymbol or FieldSymbol &&
                GetNodeAtPosition(position, n => n is CallExpressionSyntax call &&
                    (call.Target switch { NameExpressionSyntax named => named.IdentifierToken,
                        MemberAccessExpressionSyntax member => member.MemberToken, _ => null }) is { } name &&
                    name.Location.Span.Start <= position && position < name.Location.Span.End)
                    is CallExpressionSyntax invocation && model.GetSymbolInfo(invocation, CancellationToken).IndirectCallableType is not null)
                result = SemanticModel.GetAssociatedDeclaredType(model.GetTypeInfo(invocation, CancellationToken).Type);
            symbol = result ?? (symbol is null ? null : SemanticModel.GetAssociatedDeclaredType(symbol));
        }
        symbol = symbol?.GetOriginalDefinition();
        if (symbol is null || !symbol.IsSourceDefined) return null;
        SourceReference[] workspaceDeclarations = Snapshot.TryGetSymbolId(symbol,
            out WorkspaceSymbolId id)
            ? (await Snapshot.GetSymbolIndexAsync(CancellationToken)
                .ConfigureAwait(false)).Entries.Where(entry => entry.Id == id)
                .Select(entry => entry.Declaration).ToArray()
            : [];
        IEnumerable<TextLocation> locations = workspaceDeclarations.Length == 0
            ? symbol.DeclaringSyntaxReferences.Select(reference => reference.Location)
            : workspaceDeclarations.Select(reference => ToLocation(reference));
        return locations.DistinctBy(location => (ProjectPath.StableIdentity(location.Path), location.Span)).ToArray();
    }

    public async Task<TextLocation[]> GetReferencesAsync(int position, bool includeDeclaration)
    {
        SemanticModel model = await GetModelAsync().ConfigureAwait(false);
        Symbol? symbol = model.GetEditorSymbolAtPosition(Document.SyntaxTree, position, true, CancellationToken)?.Symbol;
        if (symbol is null) return Array.Empty<TextLocation>();
        symbol = (symbol is AliasSymbol { Target: NamespaceSymbol ns } ? ns : symbol).GetOriginalDefinition();
        if (symbol is SyntheticMemberSymbol or ParameterSymbol { ContainingSymbol: FunctionSymbol { AccessorKind: AccessorKind.Setter } }
            && symbol.DeclaringSyntaxReferences.IsEmpty)
        {
            var compilation = await Project.GetCompilationAsync(CancellationToken).ConfigureAwait(false);
            return compilation.SemanticModel.GetResolvedReferences(CancellationToken)
                .Where(reference => ReferenceEquals(reference.Symbol, symbol))
                .Select(reference => reference.Location).ToArray();
        }
        if (!WorkspaceIndexBuilder.TryCreateLibraryReferenceId(symbol, out WorkspaceSymbolId id) &&
            !Snapshot.TryGetSymbolId(symbol, out id))
            return Array.Empty<TextLocation>();
        WorkspaceReferenceIndex index = await Snapshot.GetReferenceIndexAsync(CancellationToken)
            .ConfigureAwait(false);
        IEnumerable<TextLocation> locations = index.FindReferences(id)
            .Select(entry => ToLocation(entry.Source));
        if (includeDeclaration)
            locations = locations.Concat(symbol.DeclaringSyntaxReferences.Select(reference => reference.Location));
        return locations.DistinctBy(location => (ProjectPath.StableIdentity(location.Path), location.Span))
            .OrderBy(location => location.Path, ProjectPath.Comparer)
            .ThenBy(location => location.Span.Start).ToArray();
    }

    public async Task<TextLocation[]> GetImplementationsAsync(int position)
    {
        SemanticModel model = await GetModelAsync().ConfigureAwait(false);
        Symbol? symbol = GetOccurrence(model, position)?.Symbol;
        if (symbol is null) return Array.Empty<TextLocation>();
        symbol = GetImplementationTarget(UnwrapAlias(symbol));
        if (!Snapshot.TryGetSymbolId(symbol, out WorkspaceSymbolId id))
            return Array.Empty<TextLocation>();

        if (symbol is DeclaredTypeSymbol)
        {
            WorkspaceTypeRelationshipIndex typeIndex = await Snapshot
                .GetTypeRelationshipIndexAsync(CancellationToken).ConfigureAwait(false);
            return typeIndex.FindTransitive(id)
                .Select(entry => ToLocation(entry.DerivedDeclaration))
                .DistinctBy(location => (ProjectPath.StableIdentity(location.Path), location.Span)).ToArray();
        }

        WorkspaceMemberRelationshipIndex memberIndex = await Snapshot
            .GetMemberRelationshipIndexAsync(CancellationToken).ConfigureAwait(false);
        WorkspaceSymbolIndex symbolIndex = await Snapshot
            .GetSymbolIndexAsync(CancellationToken).ConfigureAwait(false);
        HashSet<WorkspaceSymbolId> implementations = memberIndex.FindImplementations(id).ToHashSet();
        return symbolIndex.Entries.Where(entry => implementations.Contains(entry.Id))
            .Select(entry => ToLocation(entry.Declaration))
            .DistinctBy(location => (ProjectPath.StableIdentity(location.Path), location.Span)).ToArray();
    }

    private TextLocation ToLocation(SourceReference reference) =>
        new(Snapshot.GetDocument(reference.DocumentId).EffectiveText, reference.Span);

    public static async Task<SymbolIndexEntry[]> GetWorkspaceSymbolsAsync(WorkspaceSnapshot snapshot, string query,
        CancellationToken cancellationToken)
    {
        WorkspaceSymbolIndex index = await snapshot.GetSymbolIndexAsync(cancellationToken).ConfigureAwait(false);
        return index.Entries.Select(entry => (Entry: entry, Rank: MatchRank(entry, query)))
            .Where(item => item.Rank >= 0)
            .OrderBy(item => item.Rank).ThenBy(item => item.Entry.Name, StringComparer.Ordinal)
            .ThenBy(item => item.Entry.QualifiedName, StringComparer.Ordinal)
            .ThenBy(item => item.Entry.Id.ProjectId)
            .Select(item => item.Entry).ToArray();
    }

    private static int MatchRank(SymbolIndexEntry entry, string query)
    {
        if (string.IsNullOrEmpty(query)) return 2;
        if (entry.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ||
            entry.QualifiedName.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 0;
        if (entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            entry.QualifiedName.Contains(query, StringComparison.OrdinalIgnoreCase)) return 1;
        return -1;
    }

    private static Symbol UnwrapAlias(Symbol symbol) => symbol is AliasSymbol alias ? alias.Target : symbol;

    private static Symbol GetImplementationTarget(Symbol symbol) => symbol switch
    {
        FunctionSymbol function => function.AssociatedMember,
        _ => symbol,
    };

    public async Task<List<DocumentOutline>> GetDocumentSymbolsAsync()
    {
        SemanticModel model = await GetModelAsync().ConfigureAwait(false);
        Symbol[] symbols = model.GetDeclaredSymbols(CancellationToken)
            .Where(symbol => EditorSymbolClassifier.IsEditorVisible(symbol) &&
                symbol is not LocalVariableSymbol and not ParameterSymbol &&
                symbol.DeclaringSyntaxReferences.Any(reference =>
                    reference.Source.FileId == Document.SourceFileId))
            .ToArray();
        var nodes = new Dictionary<Symbol, DocumentOutline>(ReferenceEqualityComparer.Instance);
        foreach (Symbol symbol in symbols)
        {
            SyntaxReference declaration = symbol.DeclaringSyntaxReferences.First(reference =>
                reference.Source.FileId == Document.SourceFileId);
            var span = symbol is NamespaceSymbol
                ? TextSpan.FromBounds(SyntaxNavigator.GetSpan(declaration.Declaration).Start, declaration.Source.Length)
                : SyntaxNavigator.GetSpan(declaration.Declaration);
            nodes[symbol] = new DocumentOutline(symbol, span, declaration.Span, []);
        }
        var roots = new List<DocumentOutline>();
        foreach (Symbol symbol in symbols)
        {
            DocumentOutline node = nodes[symbol];
            if (symbol.ContainingSymbol is { } parent && nodes.TryGetValue(parent, out DocumentOutline? parentNode))
            {
                parentNode.Children.Add(node);
            }
            else roots.Add(node);
        }
        Sort(roots);
        return roots;

        static void Sort(List<DocumentOutline> items)
        {
            items.Sort((left, right) => left.Selection.Start.CompareTo(right.Selection.Start));
            foreach (DocumentOutline item in items)
                Sort(item.Children);
        }
    }
}
