using System.Collections.Immutable;
using Xenon.Compiler;
using Xenon.Compiler.Libraries;
using Xenon.Compiler.Text;

namespace Xenon.ProjectSystem;

/// <summary>
/// Editor-facing state controller. Updates are serialized, but all analysis reads are lock-free
/// against an atomically captured immutable WorkspaceSnapshot.
/// </summary>
public sealed class Workspace : IDisposable
{
    private readonly object _updateGate = new();
    private readonly string _profileName;
    private readonly string _targetTriple;
    private readonly IWorkspaceFileSystem _fileSystem;
    private readonly IWorkspaceSaveObserver _saveObserver;
    private WorkspaceSnapshot _currentSnapshot;
    private CancellationTokenSource _staleCancellation = new();
    private bool _disposed;

    private Workspace(WorkspaceSnapshot initialSnapshot, string profileName,
        IWorkspaceFileSystem fileSystem, IWorkspaceSaveObserver saveObserver,
        WorkspaceConfiguration? configuration = null, string? targetTriple = null)
    {
        _currentSnapshot = initialSnapshot;
        _profileName = profileName;
        _targetTriple = CompilationTarget.Normalize(targetTriple ?? CompilationTarget.DefaultTriple);
        _fileSystem = fileSystem;
        _saveObserver = saveObserver;
        Configuration = configuration;
    }

    public WorkspaceSnapshot CurrentSnapshot => Volatile.Read(ref _currentSnapshot);
    public string TargetTriple => _targetTriple;
    public WorkspaceId Id => CurrentSnapshot.Id;
    public WorkspaceConfiguration? Configuration { get; }

    public static Workspace Create(string inputPath, string profileName = "debug",
        CancellationToken cancellationToken = default, string? targetTriple = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        if (string.Equals(Path.GetExtension(inputPath), ".xws", StringComparison.OrdinalIgnoreCase))
            return Create(XenonWorkspaceLoader.Load(inputPath), profileName, cancellationToken, targetTriple);
        return Create(XenonProjectGraph.Load(inputPath), profileName, cancellationToken, targetTriple);
    }

    public static Workspace Create(WorkspaceConfiguration configuration,
        string profileName = "debug", CancellationToken cancellationToken = default, string? targetTriple = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return CreateCore(configuration.Graph, configuration.Id, profileName,
            cancellationToken, PhysicalWorkspaceFileSystem.Instance,
            NullWorkspaceSaveObserver.Instance, configuration, targetTriple);
    }

    public static Workspace Create(XenonProjectGraph graph, string profileName = "debug",
        CancellationToken cancellationToken = default, string? targetTriple = null)
        => CreateCore(graph, WorkspaceId.CreateNew(), profileName, cancellationToken,
            PhysicalWorkspaceFileSystem.Instance, NullWorkspaceSaveObserver.Instance, null, targetTriple);

    /// <summary>
    /// Creates an ad-hoc semantic Workspace for an editor-owned physical document. The file may
    /// already be absent from disk; in that case the overlay remains the only backing state until
    /// the editor closes or saves it.
    /// </summary>
    public static Workspace CreateOpenLooseDocument(string physicalPath, string overlayText,
        DocumentVersion version, string profileName = "debug",
        CancellationToken cancellationToken = default, string? targetTriple = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(physicalPath);
        ArgumentNullException.ThrowIfNull(overlayText);
        string normalized = NormalizePhysicalPath(physicalPath);
        string directory = Path.GetDirectoryName(normalized)!;
        string name = Path.GetFileNameWithoutExtension(normalized);
        var project = new XenonProject(name, XenonProjectType.Executable, null, directory,
            directory, null, [], [], [], [], XenonBuildProfile.Debug, XenonBuildProfile.Release);
        Workspace workspace = Create(XenonProjectGraph.Create(project, [project]), profileName,
            cancellationToken, targetTriple);
        try
        {
            workspace.AddDocument(DocumentId.CreateNew(workspace.CurrentSnapshot.RootProjectId),
                overlayText, version, normalized, isOpen: true, cancellationToken);
            return workspace;
        }
        catch
        {
            workspace.Dispose();
            throw;
        }
    }

    internal static Workspace Create(XenonProjectGraph graph,
        IWorkspaceFileSystem fileSystem, IWorkspaceSaveObserver? saveObserver = null,
        string profileName = "debug", CancellationToken cancellationToken = default) =>
        CreateCore(graph, WorkspaceId.CreateNew(), profileName, cancellationToken,
            fileSystem, saveObserver ?? NullWorkspaceSaveObserver.Instance, null);

    private static Workspace CreateCore(XenonProjectGraph graph, WorkspaceId workspaceId,
        string profileName, CancellationToken cancellationToken,
        IWorkspaceFileSystem fileSystem, IWorkspaceSaveObserver saveObserver,
        WorkspaceConfiguration? configuration, string? targetTriple = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(saveObserver);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileName);
        var idsByIdentity = graph.Projects.ToImmutableDictionary(project => project.Identity,
            _ => ProjectId.CreateNew(), ProjectPath.Comparer);
        var documents = ImmutableDictionary.CreateBuilder<ProjectId, ImmutableArray<DocumentSnapshot>>();
        foreach (XenonProject project in graph.Projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = project.GetProfile(profileName);
            ProjectId projectId = idsByIdentity[project.Identity];
            var paths = new HashSet<string>(PhysicalPathComparer);
            var projectDocuments = ImmutableArray.CreateBuilder<DocumentSnapshot>();
            foreach (string path in project.SourceFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string normalized = NormalizePhysicalPath(path);
                if (!paths.Add(normalized))
                    throw new ProjectSystemException($"project '{project.Name}' contains duplicate source '{normalized}'");
                SourceText source = SourceText.From(fileSystem.ReadAllText(normalized), normalized);
                projectDocuments.Add(new DocumentSnapshot(DocumentId.CreateNew(projectId), normalized,
                    source, null, DocumentVersion.Initial, cancellationToken: cancellationToken));
            }
            documents[projectId] = projectDocuments.ToImmutable();
        }

        WorkspaceSnapshot snapshot = BuildInitialSnapshot(workspaceId, graph, idsByIdentity,
            documents.ToImmutable(), profileName, cancellationToken, targetTriple);
        return new Workspace(snapshot, profileName, fileSystem, saveObserver, configuration, targetTriple);
    }

    public WorkspaceSnapshot OpenDocument(DocumentId documentId, string editorText,
        DocumentVersion version, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(editorText);
        return UpdateDocument(documentId, document =>
            document.OpenEditorState(editorText, version, cancellationToken));
    }

    public WorkspaceSnapshot ApplyDocumentChanges(DocumentId documentId,
        DocumentVersion expectedVersion, DocumentVersion newVersion,
        ImmutableArray<DocumentTextChange> changes, CancellationToken cancellationToken = default) =>
        UpdateDocument(documentId, document =>
    {
        if (!document.IsOpen)
            throw new InvalidOperationException($"Document '{documentId}' must be open before applying editor changes.");
        return document.ApplyChanges(expectedVersion, newVersion, changes, cancellationToken);
    });

    /// <summary>
    /// Closes the editor overlay after validating its current editor-owned version. Closing is a
    /// lifecycle transition and does not create a new <see cref="DocumentVersion"/>.
    /// </summary>
    public WorkspaceSnapshot CloseDocument(DocumentId documentId, DocumentVersion expectedVersion,
        CancellationToken cancellationToken = default)
    {
        lock (_updateGate)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            WorkspaceSnapshot current = _currentSnapshot;
            DocumentSnapshot document = current.GetDocument(documentId);
            if (!document.IsOpen)
                throw new InvalidOperationException($"Document '{documentId}' is not open.");
            EnsureCurrentVersion(document, expectedVersion);
            if (document.DiskText is null)
                return RemoveDocumentCore(current, documentId);
            var change = document.CloseEditorState(expectedVersion, cancellationToken);
            return PublishDocumentChange(current, change.Snapshot, change.Kind);
        }
    }

    public WorkspaceSnapshot SaveDocument(DocumentId documentId, DocumentVersion expectedVersion,
        CancellationToken cancellationToken = default)
    {
        lock (_updateGate)
        {
            ThrowIfDisposed();
            WorkspaceSnapshot current = _currentSnapshot;
            DocumentSnapshot document = current.GetDocument(documentId);
            if (!document.IsOpen)
                throw new InvalidOperationException($"Document '{documentId}' is not open.");
            if (document.PhysicalPath is null)
                throw new InvalidOperationException("An untitled document requires SaveDocumentAs.");
            EnsureCurrentVersion(document, expectedVersion);
            cancellationToken.ThrowIfCancellationRequested();
            SourceText disk = document.EffectiveText.WithPath(document.PhysicalPath);
            var change = document.WithBackingState(disk, document.OverlayText, cancellationToken);
            WorkspaceSnapshot candidate = BuildSynchronizedBackingSnapshot(current, change.Snapshot,
                change.Kind, document.PhysicalPath, document.EffectiveText.Text, cancellationToken);
            return CommitSave(candidate, document.PhysicalPath, document.EffectiveText.Text,
                cancellationToken);
        }
    }

    public WorkspaceSnapshot SaveDocumentAs(DocumentId documentId, string physicalPath,
        DocumentVersion expectedVersion, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(physicalPath);
        lock (_updateGate)
        {
            ThrowIfDisposed();
            WorkspaceSnapshot current = _currentSnapshot;
            DocumentSnapshot document = current.GetDocument(documentId);
            if (!document.IsOpen)
                throw new InvalidOperationException($"Document '{documentId}' is not open.");
            EnsureCurrentVersion(document, expectedVersion);
            cancellationToken.ThrowIfCancellationRequested();
            string normalized = NormalizePhysicalPath(physicalPath);
            EnsurePhysicalPathAvailable(current.GetProject(document.ProjectId), document.Id, normalized);
            SourceText effective = document.EffectiveText.WithPath(normalized);
            var replacement = new DocumentSnapshot(document.Id, normalized, effective, effective,
                document.Version, cancellationToken: cancellationToken,
                backingVersion: new BackingVersion(checked(document.BackingVersion.Value + 1)));
            WorkspaceSnapshot candidate = BuildSynchronizedBackingSnapshot(current, replacement,
                DocumentChangeKind.Declaration, normalized, document.EffectiveText.Text,
                cancellationToken);
            return CommitSave(candidate, normalized, document.EffectiveText.Text,
                cancellationToken);
        }
    }

    public WorkspaceSnapshot ReloadFromDisk(DocumentId documentId, DocumentVersion expectedVersion,
        CancellationToken cancellationToken = default)
    {
        lock (_updateGate)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            WorkspaceSnapshot current = _currentSnapshot;
            DocumentSnapshot document = current.GetDocument(documentId);
            if (document.PhysicalPath is null)
                throw new InvalidOperationException("An untitled document has no disk source to reload.");
            SourceText disk = SourceText.From(_fileSystem.ReadAllText(document.PhysicalPath),
                document.PhysicalPath, document.SourceFileId);
            EnsureCurrentVersion(document, expectedVersion);
            var change = document.WithBackingState(disk, document.OverlayText, cancellationToken);
            WorkspaceSnapshot snapshot = BuildSynchronizedBackingSnapshot(current,
                change.Snapshot, change.Kind, document.PhysicalPath, disk.Text, cancellationToken);
            Publish(snapshot);
            return snapshot;
        }
    }

    /// <summary>Adds a new logical document. Remove and re-add uses a caller-created new ID.</summary>
    public WorkspaceSnapshot AddDocument(DocumentId documentId, string text,
        DocumentVersion version, string? physicalPath = null, bool isOpen = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        lock (_updateGate)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            WorkspaceSnapshot current = _currentSnapshot;
            if (current.TryGetDocument(documentId, out _))
                throw new ArgumentException($"Document '{documentId}' already exists.", nameof(documentId));
            ProjectSnapshot project = current.GetProject(documentId.ProjectId);
            string sourcePath = physicalPath is null ? $"<untitled:{documentId.Value:D}>" :
                NormalizePhysicalPath(physicalPath);
            if (physicalPath is not null)
                EnsurePhysicalPathAvailable(project, documentId, sourcePath);
            SourceFileId sourceId = SourceFileId.CreateNew();
            SourceText? disk = null;
            if (physicalPath is not null && _fileSystem.FileExists(sourcePath))
                disk = SourceText.From(_fileSystem.ReadAllText(sourcePath), sourcePath, sourceId);
            SourceText supplied = SourceText.From(text, sourcePath, sourceId);
            if (!isOpen && disk is null) disk = supplied;
            SourceText? overlay = isOpen ? supplied : null;
            var document = new DocumentSnapshot(documentId, physicalPath is null ? null : sourcePath,
                disk, overlay, version, cancellationToken: cancellationToken);
            var documents = project.Documents.Add(document);
            return PublishProjectDocumentSet(current, project.Id, documents,
                DocumentChangeKind.Declaration, [document.Id]);
        }
    }

    public WorkspaceSnapshot RemoveDocument(DocumentId documentId)
    {
        lock (_updateGate)
        {
            ThrowIfDisposed();
            return RemoveDocumentCore(_currentSnapshot, documentId);
        }
    }

    public WorkspaceSnapshot UpdateProject(ProjectId projectId, XenonProject configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        lock (_updateGate)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            WorkspaceSnapshot current = _currentSnapshot;
            ProjectSnapshot project = current.GetProject(projectId);
            if (!string.Equals(project.Configuration.Identity, configuration.Identity,
                ProjectPath.Comparison))
                throw new ArgumentException("UpdateProject must preserve the logical project identity.", nameof(configuration));
            _ = configuration.GetProfile(_profileName);
            var configuredPaths = ImmutableArray.CreateBuilder<string>(configuration.SourceFiles.Length);
            var uniqueConfiguredPaths = new HashSet<string>(PhysicalPathComparer);
            foreach (string configuredPath in configuration.SourceFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string normalized = NormalizePhysicalPath(configuredPath);
                if (!uniqueConfiguredPaths.Add(normalized))
                    throw new ProjectSystemException(
                        $"project '{configuration.Name}' contains duplicate physical source '{normalized}'");
                configuredPaths.Add(normalized);
            }
            var existing = project.Documents.Where(document => document.PhysicalPath is not null)
                .ToDictionary(document => NormalizePhysicalPath(document.PhysicalPath!),
                    PhysicalPathComparer);
            var documents = ImmutableArray.CreateBuilder<DocumentSnapshot>();
            var changed = ImmutableHashSet.CreateBuilder<DocumentId>();
            foreach (string path in configuredPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (existing.Remove(path, out DocumentSnapshot? document)) documents.Add(document);
                else
                {
                    SourceText source = SourceText.From(_fileSystem.ReadAllText(path), path);
                    var added = new DocumentSnapshot(DocumentId.CreateNew(projectId), path, source,
                        null, DocumentVersion.Initial, cancellationToken: cancellationToken);
                    documents.Add(added);
                    changed.Add(added.Id);
                }
            }
            foreach (DocumentSnapshot untitled in project.Documents.Where(document => document.PhysicalPath is null))
                documents.Add(untitled);
            foreach (DocumentSnapshot removed in existing.Values) changed.Add(removed.Id);
            return RebuildAndPublish(current,
                new Dictionary<ProjectId, ProjectMutation>
                {
                    [projectId] = new(configuration, documents.ToImmutable(),
                        DocumentChangeKind.Declaration, changed.ToImmutable(), ConfigurationChanged: true),
                });
        }
    }

    public WorkspaceAnalysisRequest CreateAnalysisRequest(bool staleSensitive = true,
        CancellationToken cancellationToken = default)
    {
        lock (_updateGate)
        {
            ThrowIfDisposed();
            return new WorkspaceAnalysisRequest(_currentSnapshot, cancellationToken,
                _staleCancellation.Token, staleSensitive);
        }
    }

    public void Dispose()
    {
        CancellationTokenSource stale;
        lock (_updateGate)
        {
            if (_disposed) return;
            _disposed = true;
            stale = _staleCancellation;
        }
        CancelAndDisposeForLifetime(stale);
    }

    private WorkspaceSnapshot UpdateDocument(DocumentId documentId,
        Func<DocumentSnapshot, (DocumentSnapshot Snapshot, DocumentChangeKind Kind)> update)
    {
        lock (_updateGate)
        {
            ThrowIfDisposed();
            WorkspaceSnapshot current = _currentSnapshot;
            var change = update(current.GetDocument(documentId));
            return PublishDocumentChange(current, change.Snapshot, change.Kind);
        }
    }

    private WorkspaceSnapshot PublishDocumentChange(WorkspaceSnapshot current,
        DocumentSnapshot document, DocumentChangeKind kind)
    {
        WorkspaceSnapshot snapshot = BuildDocumentChange(current, document, kind);
        Publish(snapshot);
        return snapshot;
    }

    private WorkspaceSnapshot BuildDocumentChange(WorkspaceSnapshot current,
        DocumentSnapshot document, DocumentChangeKind kind)
    {
        ProjectSnapshot project = current.GetProject(document.ProjectId);
        ImmutableArray<DocumentSnapshot> documents = project.Documents
            .Select(item => item.Id == document.Id ? document : item).ToImmutableArray();
        return BuildProjectDocumentSet(current, project.Id, documents, kind, [document.Id]);
    }

    private WorkspaceSnapshot BuildSynchronizedBackingSnapshot(WorkspaceSnapshot current,
        DocumentSnapshot savedDocument, DocumentChangeKind savedKind, string committedPath,
        string committedText, CancellationToken cancellationToken)
    {
        string normalizedPath = NormalizePhysicalPath(committedPath);
        var replacements = new Dictionary<DocumentId,
            (DocumentSnapshot Document, DocumentChangeKind Kind)>
        {
            [savedDocument.Id] = (savedDocument, savedKind),
        };

        foreach (DocumentSnapshot document in current.Documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (document.Id == savedDocument.Id || document.PhysicalPath is null ||
                !PhysicalPathComparer.Equals(NormalizePhysicalPath(document.PhysicalPath),
                    normalizedPath))
                continue;

            SourceText disk = SourceText.From(committedText, document.PhysicalPath,
                document.SourceFileId);
            var change = document.WithBackingState(disk, document.OverlayText, cancellationToken);
            replacements.Add(document.Id, change);
        }

        var mutations = new Dictionary<ProjectId, ProjectMutation>();
        foreach (IGrouping<ProjectId, KeyValuePair<DocumentId,
                     (DocumentSnapshot Document, DocumentChangeKind Kind)>> group in
                 replacements.GroupBy(pair => pair.Key.ProjectId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProjectSnapshot project = current.GetProject(group.Key);
            var byId = group.ToDictionary(pair => pair.Key, pair => pair.Value.Document);
            ImmutableArray<DocumentSnapshot> documents = project.Documents.Select(document =>
                byId.TryGetValue(document.Id, out DocumentSnapshot? replacement)
                    ? replacement : document).ToImmutableArray();
            DocumentChangeKind kind = group.Max(pair => pair.Value.Kind);
            mutations.Add(project.Id, new ProjectMutation(project.Configuration, documents, kind,
                group.Select(pair => pair.Key).ToImmutableHashSet(), ConfigurationChanged: false));
        }

        return BuildSnapshot(current, mutations);
    }

    private WorkspaceSnapshot PublishProjectDocumentSet(WorkspaceSnapshot current, ProjectId projectId,
        ImmutableArray<DocumentSnapshot> documents, DocumentChangeKind kind,
        ImmutableHashSet<DocumentId> changedDocuments)
    {
        WorkspaceSnapshot snapshot = BuildProjectDocumentSet(current, projectId, documents,
            kind, changedDocuments);
        Publish(snapshot);
        return snapshot;
    }

    private WorkspaceSnapshot BuildProjectDocumentSet(WorkspaceSnapshot current, ProjectId projectId,
        ImmutableArray<DocumentSnapshot> documents, DocumentChangeKind kind,
        ImmutableHashSet<DocumentId> changedDocuments) => BuildSnapshot(current,
            new Dictionary<ProjectId, ProjectMutation>
            {
                [projectId] = new(current.GetProject(projectId).Configuration, documents,
                    kind, changedDocuments, ConfigurationChanged: false),
            });

    private WorkspaceSnapshot RemoveDocumentCore(WorkspaceSnapshot current, DocumentId documentId)
    {
        ProjectSnapshot project = current.GetProject(documentId.ProjectId);
        _ = project.GetDocument(documentId);
        return PublishProjectDocumentSet(current, project.Id,
            project.Documents.Where(document => document.Id != documentId).ToImmutableArray(),
            DocumentChangeKind.Declaration, [documentId]);
    }

    private WorkspaceSnapshot RebuildAndPublish(WorkspaceSnapshot current,
        IReadOnlyDictionary<ProjectId, ProjectMutation> mutations)
    {
        WorkspaceSnapshot snapshot = BuildSnapshot(current, mutations);
        Publish(snapshot);
        return snapshot;
    }

    private WorkspaceSnapshot BuildSnapshot(WorkspaceSnapshot current,
        IReadOnlyDictionary<ProjectId, ProjectMutation> mutations)
    {
        var configurations = current.Projects.ToDictionary(project => project.Id,
            project => mutations.TryGetValue(project.Id, out ProjectMutation? mutation)
                ? mutation.Configuration : project.Configuration);
        var documents = current.Projects.ToDictionary(project => project.Id,
            project => mutations.TryGetValue(project.Id, out ProjectMutation? mutation)
                ? mutation.Documents : project.Documents);
        foreach ((ProjectId projectId, ImmutableArray<DocumentSnapshot> projectDocuments) in documents)
            EnsureUniquePhysicalPaths(current.GetProject(projectId), projectDocuments);
        var idByIdentity = configurations.ToImmutableDictionary(pair => pair.Value.Identity,
            pair => pair.Key, ProjectPath.Comparer);
        XenonProject rootConfiguration = configurations[current.RootProjectId];
        XenonProjectGraph graph = XenonProjectGraph.Create(rootConfiguration, configurations.Values);
        var sourceMap = documents.SelectMany(pair => pair.Value.Select(document =>
                new KeyValuePair<SourceFileId, (ProjectId, DocumentId)>(document.SourceFileId,
                    (pair.Key, document.Id))))
            .ToImmutableDictionary(pair => pair.Key, pair => pair.Value);
        var built = new Dictionary<ProjectId, ProjectSnapshot>();
        var unchangedCompilationInputs = new HashSet<ProjectId>();
        var changedDeclarationSurfaces = new HashSet<ProjectId>();
        int invalidated = 0, reused = 0, compilationsRebuilt = 0, compilationsReused = 0;
        int semanticReused = 0, symbolRebuilt = 0, symbolDocumentsReused = 0;
        int referenceRebuilt = 0, referenceDocumentsReused = 0;

        foreach (XenonProject configuration in graph.BuildOrder)
        {
            ProjectId id = idByIdentity[configuration.Identity];
            ProjectSnapshot old = current.GetProject(id);
            ImmutableArray<ProjectSnapshot> references = configuration.ProjectReferences
                .Select(identity => built[idByIdentity[identity]]).ToImmutableArray();
            bool dependencyChanged = old.ProjectReferences.Length != references.Length ||
                old.ProjectReferences.Where((reference, index) => !ReferenceEquals(reference, references[index])).Any();
            bool dependencySurfaceChanged = dependencyChanged &&
                (old.ProjectReferences.Length != references.Length || references.Any(reference =>
                    changedDeclarationSurfaces.Contains(reference.Id) ||
                    old.ProjectReferences.FirstOrDefault(item => item.Id == reference.Id)?.DeclarationFingerprint !=
                    reference.DeclarationFingerprint));
            bool directChanged = mutations.TryGetValue(id, out ProjectMutation? mutation);
            var libraries = directChanged
                ? XelibReferenceLoader.CaptureMetadata(configuration.XenonLibraries, old.Libraries)
                : old.Libraries;
            bool libraryChanged = !ReferenceEquals(old.Libraries, libraries);
            if (!directChanged && !dependencyChanged)
            {
                built.Add(id, old);
                unchangedCompilationInputs.Add(id);
                reused++;
                compilationsReused++;
                semanticReused += old.Documents.Length;
                symbolDocumentsReused += old.Documents.Length;
                referenceDocumentsReused += old.Documents.Length;
                continue;
            }

            invalidated++;
            ImmutableArray<DocumentSnapshot> projectDocuments = documents[id];
            DocumentChangeKind kind = mutation?.Kind ?? DocumentChangeKind.None;
            // Opening/closing an unchanged editor overlay creates new document
            // generations, but must not invalidate the entire dependency graph.
            // Keep snapshots current while reusing compilation inputs transitively.
            bool sameDependencyInputs = old.ProjectReferences.Length == references.Length &&
                old.ProjectReferences.Zip(references).All(pair =>
                    pair.First.Id == pair.Second.Id && unchangedCompilationInputs.Contains(pair.Second.Id));
            bool sameCompilationInputs = sameDependencyInputs && mutation is not { ConfigurationChanged: true } &&
                !libraryChanged &&
                old.Documents.Length == projectDocuments.Length && old.Documents.Zip(projectDocuments)
                    .All(pair => ReferenceEquals(pair.First.SyntaxTree, pair.Second.SyntaxTree));
            if (sameCompilationInputs) unchangedCompilationInputs.Add(id);
            Compilation? reusableCompilation = sameCompilationInputs ? old.TryGetCachedCompilation() : null;
            if (reusableCompilation is null) compilationsRebuilt++;
            else
            {
                compilationsReused++;
                semanticReused += projectDocuments.Length;
            }

            // Both index keys and reference targets contain bound signatures. An unchanged
            // document can acquire new identities through its own project or any dependency.
            bool rebuildAllIndexes = dependencySurfaceChanged || libraryChanged || mutation is { ConfigurationChanged: true } ||
                kind == DocumentChangeKind.Declaration;
            if (rebuildAllIndexes) changedDeclarationSurfaces.Add(id);
            ImmutableHashSet<DocumentId> indexDocuments = kind == DocumentChangeKind.BodyOnly ? mutation!.ChangedDocuments : [];
            ProjectSymbolIndex? oldSymbols = rebuildAllIndexes ? null : old.TryGetCachedSymbolIndex();
            if (oldSymbols is null || !indexDocuments.IsEmpty) symbolRebuilt++;
            symbolDocumentsReused += oldSymbols is null ? 0 : projectDocuments.Length - indexDocuments.Count;
            ProjectReferenceIndex? oldReferences = rebuildAllIndexes ? null : old.TryGetCachedReferenceIndex();
            if (oldReferences is null || !indexDocuments.IsEmpty) referenceRebuilt++;
            referenceDocumentsReused += oldReferences is null ? 0 :
                projectDocuments.Length - indexDocuments.Count;

            built.Add(id, new ProjectSnapshot(id, new ProjectVersion(old.Version.Value + 1),
                configuration, projectDocuments, references, _profileName, sourceMap, libraries,
                reusableCompilation, oldSymbols, oldReferences, indexDocuments, indexDocuments, _targetTriple));
        }

        ImmutableArray<ProjectSnapshot> projects = built.Values.OrderBy(project => project.Id).ToImmutableArray();
        int changedCount = mutations.Values.Sum(mutation => mutation.ChangedDocuments.Count);
        int reparsed = mutations.Values.Sum(mutation => mutation.Documents.Count(document =>
            mutation.ChangedDocuments.Contains(document.Id) &&
            current.TryGetDocument(document.Id, out DocumentSnapshot? old) &&
            !ReferenceEquals(old!.SyntaxTree, document.SyntaxTree) ||
            mutation.ChangedDocuments.Contains(document.Id) && !current.TryGetDocument(document.Id, out _)));
        int treesReused = projects.SelectMany(project => project.Documents).Count(document =>
            current.TryGetDocument(document.Id, out DocumentSnapshot? old) &&
            ReferenceEquals(old!.SyntaxTree, document.SyntaxTree));
        var metrics = new IncrementalAnalysisMetrics(changedCount, reparsed, treesReused,
            invalidated, reused, compilationsRebuilt, compilationsReused, semanticReused,
            symbolRebuilt, symbolDocumentsReused, referenceRebuilt, referenceDocumentsReused);
        bool workspaceSymbolsUnchanged = changedDeclarationSurfaces.Count == 0 && mutations.Values.All(mutation =>
            mutation.Kind is DocumentChangeKind.BackingStateOnly or DocumentChangeKind.None &&
            !mutation.ConfigurationChanged);
        bool workspaceReferencesUnchanged = workspaceSymbolsUnchanged && !built.Values.Any(project =>
                current.TryGetProject(project.Id, out ProjectSnapshot? old) &&
                (old!.ProjectReferences.Length != project.ProjectReferences.Length ||
                old.ProjectReferences.Where((reference, index) =>
                    !ReferenceEquals(reference, project.ProjectReferences[index])).Any()));
        var snapshot = new WorkspaceSnapshot(current.Id,
            new WorkspaceGeneration(current.Generation.Value + 1),
            current.RootProjectId, projects, metrics, sourceMap,
            workspaceSymbolsUnchanged ? current.TryGetCachedSymbolIndex() : null,
            workspaceReferencesUnchanged ? current.TryGetCachedReferenceIndex() : null);
        return snapshot;
    }

    private static WorkspaceSnapshot BuildInitialSnapshot(WorkspaceId workspaceId,
        XenonProjectGraph graph,
        ImmutableDictionary<string, ProjectId> idsByIdentity,
        ImmutableDictionary<ProjectId, ImmutableArray<DocumentSnapshot>> documents,
        string profileName, CancellationToken cancellationToken, string? targetTriple)
    {
        var sourceMap = documents.SelectMany(pair => pair.Value.Select(document =>
                new KeyValuePair<SourceFileId, (ProjectId, DocumentId)>(document.SourceFileId,
                    (pair.Key, document.Id))))
            .ToImmutableDictionary(pair => pair.Key, pair => pair.Value);
        var built = new Dictionary<ProjectId, ProjectSnapshot>();
        foreach (XenonProject configuration in graph.BuildOrder)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProjectId id = idsByIdentity[configuration.Identity];
            ImmutableArray<ProjectSnapshot> references = configuration.ProjectReferences
                .Select(identity => built[idsByIdentity[identity]]).ToImmutableArray();
            built[id] = new ProjectSnapshot(id, ProjectVersion.Initial, configuration,
                documents[id], references, profileName, sourceMap,
                XelibReferenceLoader.CaptureMetadata(configuration.XenonLibraries), targetTriple: targetTriple);
        }
        ImmutableArray<ProjectSnapshot> projects = built.Values.OrderBy(project => project.Id).ToImmutableArray();
        int documentCount = projects.Sum(project => project.Documents.Length);
        return new WorkspaceSnapshot(workspaceId, WorkspaceGeneration.Initial,
            idsByIdentity[graph.Root.Identity],
            projects, IncrementalAnalysisMetrics.Initial(documentCount, projects.Length), sourceMap);
    }

    private WorkspaceSnapshot CommitSave(WorkspaceSnapshot candidate, string physicalPath,
        string text, CancellationToken cancellationToken)
    {
        _saveObserver.CandidatePrepared();
        CancellationTokenSource? nextStaleCancellation = new();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            // This is the save commit boundary. Once the write begins, caller cancellation is
            // deliberately ignored and the already-built matching snapshot is always published.
            _fileSystem.WriteAllText(physicalPath, text);
            Publish(candidate, nextStaleCancellation);
            nextStaleCancellation = null;
            return candidate;
        }
        finally
        {
            nextStaleCancellation?.Dispose();
        }
    }

    private void Publish(WorkspaceSnapshot snapshot,
        CancellationTokenSource? nextStaleCancellation = null)
    {
        CancellationTokenSource stale = _staleCancellation;
        _staleCancellation = nextStaleCancellation ?? new CancellationTokenSource();
        Volatile.Write(ref _currentSnapshot, snapshot);
        CancelAndDisposeForLifetime(stale);
    }

    private static void CancelAndDisposeForLifetime(CancellationTokenSource cancellation)
    {
        try { cancellation.Cancel(); }
        catch (AggregateException)
        {
            // Consumer callback failures cannot roll back publication or interrupt retirement.
        }
        catch (ObjectDisposedException)
        {
            // A concurrent lifetime path already released the source.
        }
        finally { cancellation.Dispose(); }
    }

    private static StringComparer PhysicalPathComparer => ProjectPath.Comparer;

    private static string NormalizePhysicalPath(string path) => ProjectPath.Normalize(path);

    private static void EnsurePhysicalPathAvailable(ProjectSnapshot project,
        DocumentId documentId, string normalizedPath)
    {
        DocumentSnapshot? owner = project.Documents.FirstOrDefault(document =>
            document.Id != documentId && document.PhysicalPath is not null &&
            PhysicalPathComparer.Equals(NormalizePhysicalPath(document.PhysicalPath), normalizedPath));
        if (owner is not null)
            throw new ProjectSystemException(
                $"project '{project.Configuration.Name}' already owns physical source '{normalizedPath}' " +
                $"as document '{owner.Id}'");
    }

    private static void EnsureUniquePhysicalPaths(ProjectSnapshot project,
        ImmutableArray<DocumentSnapshot> documents)
    {
        var owners = new Dictionary<string, DocumentId>(PhysicalPathComparer);
        foreach (DocumentSnapshot document in documents)
        {
            if (document.PhysicalPath is null) continue;
            string path = NormalizePhysicalPath(document.PhysicalPath);
            if (owners.TryAdd(path, document.Id)) continue;
            throw new ProjectSystemException(
                $"project '{project.Configuration.Name}' contains duplicate physical source '{path}' " +
                $"owned by documents '{owners[path]}' and '{document.Id}'");
        }
    }

    private static void EnsureCurrentVersion(DocumentSnapshot document,
        DocumentVersion expectedVersion)
    {
        if (expectedVersion != document.Version)
            throw new StaleDocumentVersionException(document.Id, document.Version, expectedVersion);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private sealed record ProjectMutation(XenonProject Configuration,
        ImmutableArray<DocumentSnapshot> Documents, DocumentChangeKind Kind,
        ImmutableHashSet<DocumentId> ChangedDocuments, bool ConfigurationChanged);
}
