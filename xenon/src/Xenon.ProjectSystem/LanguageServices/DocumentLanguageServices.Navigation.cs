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
            if (result is null && node is LiteralExpressionSyntax { LiteralToken.Kind: SyntaxKind.NullKeyword })
                result = SemanticModel.GetAssociatedDeclaredType(model.GetTypeInfo(node, CancellationToken).ConvertedType);
            if (result is null &&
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
        if (!Snapshot.TryGetRelationshipId(symbol, out WorkspaceSymbolId id))
            return Array.Empty<TextLocation>();
        if (symbol is TemplateSymbol or TemplateMemberRequirementSymbol)
            return await GetStructuralImplementationsAsync(symbol, id).ConfigureAwait(false);

        if (symbol is DeclaredTypeSymbol)
        {
            WorkspaceTypeRelationshipIndex typeIndex = await Snapshot
                .GetTypeRelationshipIndexAsync(CancellationToken).ConfigureAwait(false);
            var candidates = typeIndex.FindTransitive(id);
            var annotation = GetNodeAtPosition(position, node => node is NamedTypeSyntax named &&
                named.NameToken.Location.Span.Start <= position && position < named.NameToken.Location.Span.End);
            var requested = annotation is null ? symbol : model.GetTypeInfo(annotation, CancellationToken).Type;
            if (requested is InterfaceTypeSymbol { GenericDefinition: not null, IsOpenGenericType: false } closed)
            {
                var matches = new List<TextLocation>();
                foreach (var candidate in candidates)
                {
                    var declaration = candidate.DerivedDeclaration;
                    var document = Snapshot.GetDocument(declaration.DocumentId);
                    var semantic = await Snapshot.GetProject(declaration.ProjectId)
                        .GetSemanticModelAsync(document.Id, CancellationToken).ConfigureAwait(false);
                    var derived = semantic.GetEditorSymbolAtPosition(document.SyntaxTree, declaration.Span.Start,
                        true, CancellationToken)?.Symbol;
                    IEnumerable<InterfaceTypeSymbol> interfaces = derived switch
                    {
                        StructTypeSymbol s => s.ImplementedInterfaces,
                        InterfaceTypeSymbol i => i.SelfAndBaseInterfaces,
                        _ => [],
                    };
                    if (interfaces.Any(candidateType => MatchesClosedInterface(candidateType, closed)))
                        matches.Add(ToLocation(declaration));
                }
                return matches.ToArray();
            }
            return candidates.Select(entry => ToLocation(entry.DerivedDeclaration))
                .DistinctBy(location => (ProjectPath.StableIdentity(location.Path), location.Span)).ToArray();
        }

        if (symbol.ContainingSymbol is InterfaceTypeSymbol)
        {
            bool At(TextSpan span) => span.Start <= position && position < span.End;
            var access = GetNodeAtPosition(position, node => node switch
            {
                MemberAccessExpressionSyntax m => At(m.MemberToken.Location.Span),
                IndexExpressionSyntax index => At(index.OpenBracketToken.Location.Span),
                _ => false,
            });
            var receiver = access switch { MemberAccessExpressionSyntax m => m.Receiver,
                IndexExpressionSyntax index => index.Receiver, _ => null };
            var receiverType = receiver is null ? null : model.GetTypeInfo(receiver, CancellationToken).Type;
            if (receiverType is not null && OperatorFacts.ValueType(receiverType) is InterfaceTypeSymbol
                { GenericDefinition: not null, IsOpenGenericType: false } closedReceiver)
                return await GetClosedMemberImplementationsAsync(closedReceiver, id).ConfigureAwait(false);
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

    private async Task<TextLocation[]> GetClosedMemberImplementationsAsync(InterfaceTypeSymbol receiver, WorkspaceSymbolId memberId)
    {
        var declarations = new HashSet<SourceReference>();
        foreach (var project in Snapshot.Projects)
        {
            var compilation = await project.GetCompilationAsync(CancellationToken).ConfigureAwait(false);
            foreach (var structure in WorkspaceSnapshot.EnumerateTypes(compilation.SemanticModel.GlobalNamespace).OfType<StructTypeSymbol>())
            {
                CancellationToken.ThrowIfCancellationRequested();
                foreach (var contract in structure.ImplementedInterfaces.Where(contract => MatchesClosedInterface(contract, receiver)))
                    foreach (var member in contract.AllMethods)
                        if (Snapshot.TryGetSymbolId(member.AssociatedMember, out var id) && id == memberId &&
                            structure.FindInterfaceImplementation(member) is { } implementation &&
                            Snapshot.GetDeclaration(implementation.AssociatedMember.GetOriginalDefinition()) is { } declaration)
                            declarations.Add(declaration);
            }
        }
        return declarations.OrderBy(d => d.Path, ProjectPath.Comparer).ThenBy(d => d.Span.Start).Select(ToLocation).ToArray();
    }

    private async Task<TextLocation[]> GetStructuralImplementationsAsync(Symbol target, WorkspaceSymbolId targetId)
    {
        var requested = target is TemplateMemberRequirementSymbol member ? member.Template : (TemplateSymbol)target;
        if (!Snapshot.TryGetSymbolId(requested, out var templateId)) return [];
        var namespacePath = new Stack<string>();
        for (var ns = requested.ContainingSymbol as NamespaceSymbol; ns?.Parent is not null; ns = ns.Parent)
            namespacePath.Push(ns.Name);
        var matcher = new TemplateConformanceMatcher();
        var declarations = new HashSet<SourceReference>();
        foreach (var project in Snapshot.Projects)
        {
            var compilation = await project.GetCompilationAsync(CancellationToken).ConfigureAwait(false);
            NamespaceSymbol? ns = compilation.SemanticModel.GlobalNamespace;
            foreach (var name in namespacePath)
                ns = ns?.Namespaces.FirstOrDefault(child => child.Name == name);
            var template = ns?.Templates.FirstOrDefault(t => t.Name == requested.Name &&
                Snapshot.TryGetSymbolId(t, out var localId) && localId == templateId);
            if (template is null) continue;
            var requirement = template.Members.FirstOrDefault(m => Snapshot.TryGetSymbolId(m, out var id) && id == targetId);
            if (target is TemplateMemberRequirementSymbol && requirement is null) continue;
            foreach (var concrete in WorkspaceSnapshot.EnumerateTypes(compilation.SemanticModel.GlobalNamespace).OfType<StructTypeSymbol>())
            {
                CancellationToken.ThrowIfCancellationRequested();
                if (concrete.IsOpenGenericType || !matcher.Match(concrete, template).IsValid) continue;
                IEnumerable<Symbol> matches = requirement is null ? [concrete] : matcher.GetImplementingMembers(concrete, requirement);
                foreach (var match in matches)
                    if (Snapshot.GetDeclaration(match.GetOriginalDefinition()) is { } declaration) declarations.Add(declaration);
            }
        }
        return declarations.OrderBy(d => d.Path, ProjectPath.Comparer).ThenBy(d => d.Span.Start).Select(ToLocation).ToArray();
    }

    private bool MatchesClosedInterface(InterfaceTypeSymbol candidate, InterfaceTypeSymbol requested)
    {
        var substitutions = new Dictionary<GenericParameterSymbol, TypeSymbol>();
        if (!MatchesTypePattern(candidate, requested, substitutions)) return false;
        bool DerivesFrom(StructTypeSymbol value, StructTypeSymbol required)
        {
            for (StructTypeSymbol? current = value; current is not null; current = current.BaseType)
                if (MatchesTypePattern(required, current, new(substitutions))) return true;
            return false;
        }
        return substitutions.All(pair => pair.Key.Constraints.All(constraint =>
            pair.Value is StructTypeSymbol value && constraint.Target switch
            {
                InterfaceTypeSymbol contract => value.ImplementedInterfaces.Any(implemented =>
                    MatchesTypePattern(contract, implemented, new(substitutions))),
                StructTypeSymbol baseType => DerivesFrom(value, baseType),
                TemplateSymbol template => new TemplateConformanceMatcher().Match(value, template).IsValid,
                _ => false,
            }));
    }

    // Each candidate is bound in its own compilation. Workspace identity distinguishes
    // same-named declarations across projects while preserving repeated type parameters.
    private bool MatchesTypePattern(TypeSymbol pattern, TypeSymbol actual,
        Dictionary<GenericParameterSymbol, TypeSymbol> substitutions)
    {
        if (pattern is GenericParameterSymbol parameter)
        {
            if (substitutions.TryGetValue(parameter, out var earlier))
                return MatchesTypePattern(earlier, actual, substitutions);
            substitutions.Add(parameter, actual);
            return true;
        }
        if (TypeIdentity.AreSame(pattern, actual)) return true;
        bool Match(TypeSymbol first, TypeSymbol second) => MatchesTypePattern(first, second, substitutions);
        bool MatchList(IReadOnlyList<TypeSymbol> first, IReadOnlyList<TypeSymbol> second) =>
            first.Count == second.Count && first.Zip(second).All(pair => Match(pair.First, pair.Second));
        bool SameDeclaration(DeclaredTypeSymbol first, DeclaredTypeSymbol second) =>
            Snapshot.TryGetSymbolId(first, out var leftId) && Snapshot.TryGetSymbolId(second, out var rightId) && leftId == rightId;
        return (pattern, actual) switch
        {
            (InterfaceTypeSymbol a, InterfaceTypeSymbol b) =>
                SameDeclaration(a, b) && MatchList(a.TypeArguments, b.TypeArguments),
            (StructTypeSymbol a, StructTypeSymbol b) =>
                SameDeclaration(a, b) && MatchList(a.TypeArguments, b.TypeArguments),
            (EnumTypeSymbol a, EnumTypeSymbol b) => SameDeclaration(a, b),
            (PointerTypeSymbol a, PointerTypeSymbol b) => a.IsReadonly == b.IsReadonly && Match(a.ElementType, b.ElementType),
            (ReferenceTypeSymbol a, ReferenceTypeSymbol b) => a.IsReadonly == b.IsReadonly && Match(a.ElementType, b.ElementType),
            (ArrayTypeSymbol a, ArrayTypeSymbol b) => a.Rank == b.Rank && Match(a.ElementType, b.ElementType),
            (AtomicTypeSymbol a, AtomicTypeSymbol b) => Match(a.ElementType, b.ElementType),
            (OwnershipTypeSymbol a, OwnershipTypeSymbol b) => a.OwnershipKind == b.OwnershipKind && Match(a.ElementType, b.ElementType),
            (LifetimeModifierTypeSymbol a, LifetimeModifierTypeSymbol b) => a.ModifierKind == b.ModifierKind && Match(a.ElementType, b.ElementType),
            (FunctionPointerTypeSymbol a, FunctionPointerTypeSymbol b) => Match(a.ReturnType, b.ReturnType) && MatchList(a.ParameterTypes, b.ParameterTypes),
            (FunctionValueTypeSymbol a, FunctionValueTypeSymbol b) => Match(a.ReturnType, b.ReturnType) && MatchList(a.ParameterTypes, b.ParameterTypes),
            _ => false,
        };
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
            if (symbol.ContainingSymbol is { } parent && nodes.TryGetValue(parent, out DocumentOutline? parentNode) &&
                parentNode.Span.Start <= node.Span.Start && node.Span.End <= parentNode.Span.End)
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
