using Xenon.Compiler.Diagnostics;
using Xenon.Compiler.Semantics;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;

namespace Xenon.ProjectSystem.LanguageServices;

/// <summary>Editor queries against one immutable document generation. Positions are UTF-16 source offsets.</summary>
public sealed partial class DocumentLanguageServices
{
    public DocumentLanguageServices(WorkspaceSnapshot snapshot, DocumentId documentId,
        CancellationToken cancellationToken = default)
    {
        Snapshot = snapshot;
        Document = snapshot.GetDocument(documentId);
        Project = snapshot.GetProject(Document.ProjectId);
        CancellationToken = cancellationToken;
    }

    public WorkspaceSnapshot Snapshot { get; }
    public ProjectSnapshot Project { get; }
    public DocumentSnapshot Document { get; }
    private CancellationToken CancellationToken { get; }
    private Task<SemanticModel> GetModelAsync() => Project.GetSemanticModelAsync(Document.Id, CancellationToken);

    private void CheckPosition(int position)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(position, Document.EffectiveText.Length);
        CancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Returns the token containing the offset, including the zero-width end-of-file token at EOF.</summary>
    public SyntaxToken? GetTokenAtPosition(int position)
    {
        CheckPosition(position);
        var tokens = Document.SyntaxTree.Tokens;
        int low = 0, high = tokens.Length - 1;
        while (low <= high)
        {
            int middle = low + (high - low) / 2;
            var token = tokens[middle];
            var span = token.Location.Span;
            if (position < span.Start) high = middle - 1;
            else if (position == span.Start || position < span.End) return token;
            else low = middle + 1;
        }
        return null;
    }

    public SyntaxNode? GetNodeAtPosition(int position, Func<SyntaxNode, bool>? predicate = null)
    {
        CheckPosition(position);
        return SyntaxNavigator.FindInnermostNode(Document.SyntaxTree.Root, position, predicate);
    }

    public async Task<TypeInfo?> GetTypeAtPositionAsync(int position)
    {
        var node = GetNodeAtPosition(position, node => node is ExpressionSyntax or TypeSyntax);
        var model = await GetModelAsync().ConfigureAwait(false);
        var occurrence = GetOccurrence(model, position);
        if (occurrence is { } match && position < match.Span.End &&
            match.Symbol.DeclaringSyntaxReferences.Any(reference =>
                reference.Source.FileId == Document.SourceFileId && reference.Span == match.Span) &&
            SemanticModel.GetAssociatedType(UnwrapAlias(match.Symbol)) is { } declaredType)
            return new TypeInfo(declaredType, declaredType);
        return node is null ? null : model.GetTypeInfo(node, CancellationToken);
    }

    public async Task<(Symbol Symbol, TextSpan Span)?> GetSymbolAtPositionAsync(int position) =>
        GetOccurrence(await GetModelAsync().ConfigureAwait(false), position);

    private (Symbol Symbol, TextSpan Span)? GetOccurrence(SemanticModel model, int position) =>
        model.GetEditorSymbolAtPosition(Document.SyntaxTree, position, CancellationToken);

    public async Task<Diagnostic[]> GetDiagnosticsAsync() =>
        (await GetModelAsync().ConfigureAwait(false)).GetDiagnostics(CancellationToken)
            .Where(diagnostic => diagnostic.Location.Source.FileId == Document.SourceFileId).ToArray();

    public async Task<InlayHint[]> GetInlayHintsAsync(TextSpan span)
    {
        CheckPosition(span.Start);
        ArgumentOutOfRangeException.ThrowIfNegative(span.Length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(span.Length, Document.EffectiveText.Length - span.Start);
        SemanticModel model = await GetModelAsync().ConfigureAwait(false);
        var hints = new List<InlayHint>();
        foreach (var variable in SyntaxNavigator.DescendantNodesAndSelf(Document.SyntaxTree.Root)
                     .OfType<VariableDeclarationStatementSyntax>())
        {
            CancellationToken.ThrowIfCancellationRequested();
            int position = variable.IdentifierToken.Location.Span.End;
            if (variable.Type is InferredTypeSyntax && !variable.IdentifierToken.IsMissing &&
                position >= span.Start && position <= span.End &&
                model.GetDeclaredSymbol(variable, CancellationToken) is LocalVariableSymbol { Type: not ErrorTypeSymbol } local)
                hints.Add(new InlayHint(position, local.Type.ToDisplayString()));
        }
        return hints.ToArray();
    }
}

public sealed record InlayHint(int Position, string Type);
public sealed record HoverInfo(string Display, SymbolDocumentation? Documentation, TextSpan Span);
public sealed record RenameTarget(TextSpan Span, string Name);
public sealed class RenameException(string message) : Exception(message);
public sealed record CompletionCandidate(string Name, EditorSymbolKind? Kind, string Detail, SymbolDocumentation? Documentation);
public sealed record SignatureParameter(string? Name, string Display, string? Documentation);
public sealed record SignatureCandidate(Symbol Symbol, string Display, SignatureParameter[] Parameters);
public sealed record SignatureResult(SignatureCandidate[] Candidates, int ActiveSignature, int ActiveParameter);
public sealed record DocumentOutline(Symbol Symbol, TextSpan Span, TextSpan Selection, List<DocumentOutline> Children);
