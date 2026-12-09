using Xenon.Compiler.Semantics;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;

namespace Xenon.ProjectSystem.LanguageServices;

public sealed partial class DocumentLanguageServices
{
    public async Task<RenameTarget> PrepareRenameAsync(int position)
    {
        SemanticModel model = await GetModelAsync().ConfigureAwait(false);
        var (target, span) = GetEditableOccurrence(model, position);
        return new RenameTarget(span, target.Name);
    }

    public async Task<SourceReference[]> GetRenameLocationsAsync(int position, string newName)
    {
        if (!SyntaxFacts.IsUserIdentifier(newName)) throw new RenameException($"'{newName}' is not a valid Xenon identifier.");
        SemanticModel model = await GetModelAsync().ConfigureAwait(false);
        var (target, _) = GetEditableOccurrence(model, position);
        if (string.Equals(target.Name, newName, StringComparison.Ordinal))
            return [];
        if (!Snapshot.TryGetSymbolId(target, out WorkspaceSymbolId id))
            throw new RenameException("The symbol has no editable Workspace identity.");
        WorkspaceSymbolIndex symbols = await Snapshot.GetSymbolIndexAsync(CancellationToken)
            .ConfigureAwait(false);
        WorkspaceMemberRelationshipIndex relationships = await Snapshot
            .GetMemberRelationshipIndexAsync(CancellationToken).ConfigureAwait(false);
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
                throw new RenameException("The physical declaration has incompatible semantic identities across projects.");
            foreach (WorkspaceSymbolId related in shared.Entries.Select(entry => entry.Id)
                         .Concat(relationships.GetFamily(current)))
                if (family.Add(related)) pending.Enqueue(related);
        }
        if (relationships.HasNonEditableMember(family) || family.Select(member =>
                symbols.Entries.SingleOrDefault(entry => entry.Id == member))
                .OfType<SymbolIndexEntry>().Any(entry => !entry.CanRename))
            throw new RenameException("The complete semantic member family is not safely editable.");
        if (model.HasRenameConflict(target, newName, CancellationToken) ||
            await Snapshot.HasRenameConflictAsync(family, newName, CancellationToken)
                .ConfigureAwait(false))
            throw new RenameException($"Renaming to '{newName}' would create a duplicate declaration.");
        WorkspaceReferenceIndex index = await Snapshot.GetReferenceIndexAsync(CancellationToken)
            .ConfigureAwait(false);
        ReferenceIndexEntry[] familyReferences = index.Entries.Where(entry => family.Contains(entry.Target)).ToArray();
        var familyPhysicalReferences = familyReferences.Select(entry => PhysicalKey(entry.Source)).ToHashSet();
        if (index.Entries.Any(entry => familyPhysicalReferences.Contains(PhysicalKey(entry.Source)) &&
                !family.Contains(entry.Target) && !IsOwnedConstructor(entry.Target)))
            throw new RenameException("A shared physical reference has incompatible semantic targets across projects.");

        var occurrences = familyReferences.Select(entry => entry.Source)
            .Where(source => Snapshot.GetDocument(source.DocumentId).EffectiveText.GetText(source.Span) == target.Name)
            .ToList();
        foreach (WorkspaceSymbolId member in family)
        {
            SymbolIndexEntry? declaration = symbols.Entries.SingleOrDefault(entry => entry.Id == member);
            if (declaration is null)
            {
                if (member != id || Snapshot.GetDeclaration(target) is not { } directDeclaration)
                    throw new RenameException("The complete semantic member family is not safely editable.");
                if (Snapshot.Documents.Count(document => document.PhysicalPath is not null &&
                        ProjectPath.Comparer.Equals(document.PhysicalPath, directDeclaration.Path)) > 1)
                    throw new RenameException("A shared physical declaration cannot be proven semantically compatible.");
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
                     item.Path, ProjectPath.Comparer))
        {
            SourceReference[] ordered = document.OrderBy(item => item.Span.Start)
                .ThenBy(item => item.Span.Length).ToArray();
            for (int positionIndex = 1; positionIndex < ordered.Length; positionIndex++)
                if (ordered[positionIndex - 1].Span.End > ordered[positionIndex].Span.Start)
                    throw new RenameException("Rename would create conflicting overlapping physical edits.");
        }
        await RenameVerification.VerifyAsync(Snapshot, normalized, target.Name, newName, CancellationToken)
            .ConfigureAwait(false);
        return normalized;

        static (string Path, TextSpan Span) PhysicalKey(SourceReference source) =>
            (ProjectPath.StableIdentity(source.Path), source.Span);

        bool IsOwnedConstructor(WorkspaceSymbolId candidate) => symbols.Entries
            .SingleOrDefault(entry => entry.Id == candidate) is
            { FunctionKind: FunctionKind.Constructor, ContainingSymbolId: { } owner } && family.Contains(owner);
    }

    private (Symbol, TextSpan) GetEditableOccurrence(SemanticModel model, int position)
    {
        var occurrence = model.GetEditorSymbolAtPosition(Document.SyntaxTree, position, true, CancellationToken)
            ?? throw new RenameException("No resolved symbol exists at the requested position.");
        Symbol target = GetRenameTarget(occurrence.Symbol)!.GetOriginalDefinition();
        EnsureRenameable(target);
        if (Document.EffectiveText.GetText(occurrence.Span) != target.Name)
            throw new RenameException("This occurrence does not spell an editable identifier.");
        return (target, occurrence.Span);
    }

    private static void EnsureRenameable(Symbol? symbol)
    {
        if (symbol is null) throw new RenameException("No resolved symbol exists at the requested position.");
        if (symbol is AliasSymbol { Target: NamespaceSymbol })
            throw new RenameException("Namespace-alias rename requires a complete index of namespace qualifiers.");
        if (symbol is NamespaceSymbol)
            throw new RenameException("Namespace rename is not supported as one namespace may have multiple declarations.");
        if (!EditorSymbolClassifier.CanRename(symbol))
            throw new RenameException("The symbol has no safe user-editable identifier.");
    }

    private static Symbol? GetRenameTarget(Symbol? symbol) => symbol is FunctionSymbol
        { AllocationOperation: not AllocationOperation.None, ContainingType: not null } allocation
        ? allocation.ContainingType : symbol is FunctionSymbol
        { FunctionKind: FunctionKind.Constructor or FunctionKind.Destructor, ContainingType: not null } function
        ? function.ContainingType?.GetOriginalDefinition() : symbol?.GetOriginalDefinition();
}
