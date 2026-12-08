using System.Collections.Immutable;
using System.Text;
using Xenon.Compiler.Diagnostics;
using Xenon.Compiler.Semantics;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Text;

namespace Xenon.ProjectSystem.LanguageServices;

internal static class RenameVerification
{
    private readonly record struct Binding(int Position, SymbolKind Kind, SourceFileId File, int Declaration, string? External);

    public static async Task VerifyAsync(WorkspaceSnapshot snapshot, SourceReference[] edits, string oldName,
        string newName, CancellationToken cancellationToken)
    {
        var byPath = edits.GroupBy(edit => edit.Path, ProjectPath.Comparer).ToDictionary(group => group.Key,
            group => group.Select(edit => edit.Span.Start).Order().ToArray(), ProjectPath.Comparer);
        var byFile = new Dictionary<SourceFileId, int[]>();
        var changed = new Dictionary<DocumentId, DocumentSnapshot>();
        foreach (var document in snapshot.Documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!byPath.TryGetValue(document.EffectiveText.Path, out var starts)) continue;
            byFile.Add(document.SourceFileId, starts);
            var builder = new StringBuilder(document.EffectiveText.Length);
            string original = document.EffectiveText.Text;
            int previous = 0;
            foreach (int start in starts)
            {
                if (start + oldName.Length > original.Length || !original.AsSpan(start, oldName.Length).SequenceEqual(oldName))
                    throw new RenameException("The shared document has a different spelling at an edit.");
                builder.Append(original, previous, start - previous).Append(newName);
                previous = start + oldName.Length;
            }
            builder.Append(original, previous, original.Length - previous);
            changed.Add(document.Id, new DocumentSnapshot(document.Id, document.PhysicalPath, document.DiskText,
                document.EffectiveText.WithText(builder.ToString()), document.Version, cancellationToken: cancellationToken,
                backingVersion: document.BackingVersion, conditionalOptions: document.SyntaxTree.ConditionalOptions));
        }

        var projects = new Dictionary<ProjectId, ProjectSnapshot>();
        ProjectSnapshot Preview(ProjectSnapshot project)
        {
            if (projects.TryGetValue(project.Id, out var cached)) return cached;
            var references = project.ProjectReferences.Select(Preview).ToImmutableArray();
            var preview = project.Documents.Any(document => changed.ContainsKey(document.Id)) ||
                !references.SequenceEqual(project.ProjectReferences)
                ? project.WithPreviewDocuments([..project.Documents.Select(document => changed.GetValueOrDefault(document.Id, document))], references)
                : project;
            projects.Add(project.Id, preview);
            return preview;
        }

        foreach (var project in snapshot.Projects)
        {
            ProjectSnapshot preview = Preview(project);
            if (ReferenceEquals(project, preview)) continue;
            foreach (var doc in project.Documents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var before = await project.GetSemanticModelAsync(doc.Id, cancellationToken).ConfigureAwait(false);
                var after = await preview.GetSemanticModelAsync(doc.Id, cancellationToken).ConfigureAwait(false);
                var previousErrors = before.GetDiagnostics(cancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => (d.Id, Position: Offset(doc.SourceFileId, d.Location.Span.Start, true))).ToHashSet();
                if (after.GetDiagnostics(cancellationToken).Any(d => d.Severity == DiagnosticSeverity.Error &&
                    !previousErrors.Contains((d.Id, d.Location.Span.Start))))
                    throw new RenameException($"Renaming to '{newName}' would introduce a compiler error.");
                var bindings = Bindings(after, false).ToHashSet();
                if (Bindings(before, true).Any(binding => !bindings.Contains(binding)))
                    throw new RenameException($"Renaming to '{newName}' would change the target of an existing reference.");
            }
        }

        IEnumerable<Binding> Bindings(SemanticModel model, bool original)
        {
            foreach (var reference in model.GetResolvedReferences(cancellationToken))
            {
                var use = reference.Location;
                var spelling = use.Source.Text.AsSpan(use.Span.Start, use.Span.Length);
                if (!spelling.SequenceEqual(newName) && !spelling.SequenceEqual(oldName)) continue;
                var symbol = reference.Symbol.GetOriginalDefinition();
                int usePosition = Offset(use.Source.FileId, use.Span.Start, original);
                if (symbol.Locations is { IsEmpty: false } locations)
                {
                    var declaration = locations[0];
                    yield return new Binding(usePosition, symbol.Kind, declaration.Source.FileId,
                        Offset(declaration.Source.FileId, declaration.Span.Start, original), null);
                }
                else yield return new Binding(usePosition, symbol.Kind, default, 0,
                    symbol.ToDisplayString(SymbolDisplayFormat.QualifiedSignature));
            }
        }

        int Offset(SourceFileId file, int start, bool original)
        {
            if (!original || !byFile.TryGetValue(file, out var starts)) return start;
            int preceding = Array.BinarySearch(starts, start);
            if (preceding < 0) preceding = ~preceding;
            return start + preceding * (newName.Length - oldName.Length);
        }
    }
}
