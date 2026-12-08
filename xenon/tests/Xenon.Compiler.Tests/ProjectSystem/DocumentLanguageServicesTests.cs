using Xenon.Compiler.Semantics;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;
using Xenon.ProjectSystem;
using Xenon.ProjectSystem.LanguageServices;
using Xunit;

namespace Xenon.Compiler.Tests.ProjectSystem;

public sealed class DocumentLanguageServicesTests
{
    [Fact]
    public async Task DirectEditorQueriesShareTheBoundDeclarationAndSourceOffsets()
    {
        const string api = "namespace App; public int Echo(int x) { return x; }";
        const string source = "namespace App; int Use() { var answer = Echo(42); return answer; }";
        using var directory = new WorkspaceTestDirectory();
        directory.WriteProject("App", "static-library", sources: [("api.xe", api), ("use.xe", source)]);
        using var workspace = directory.CreateWorkspace();
        var snapshot = workspace.CurrentSnapshot;
        var document = snapshot.Documents.Single(item => item.EffectiveText.Text == source);
        var services = new DocumentLanguageServices(snapshot, document.Id);
        int call = source.IndexOf("Echo", StringComparison.Ordinal);
        var span = new TextSpan(call, 4);
        Assert.Equal("Echo", services.GetTokenAtPosition(call)!.Text);
        Assert.Null(services.GetTokenAtPosition(call - 1));
        Assert.Equal(SyntaxKind.EndOfFileToken, services.GetTokenAtPosition(source.Length)!.Kind);
        Assert.IsType<NameExpressionSyntax>(services.GetNodeAtPosition(call, node => node is ExpressionSyntax));
        Assert.Equal("int", (await services.GetTypeAtPositionAsync(call + 5))!.Value.Type.ToDisplayString());
        int declaration = source.IndexOf("answer", StringComparison.Ordinal);
        int use = source.LastIndexOf("answer", StringComparison.Ordinal);
        var declared = (await services.GetSymbolAtPositionAsync(declaration))!.Value;
        var referenced = (await services.GetSymbolAtPositionAsync(use))!.Value;
        Assert.Same(declared.Symbol, referenced.Symbol);
        Assert.Equal(new TextSpan(declaration, 6), declared.Span);
        Assert.Equal(new TextSpan(use, 6), referenced.Span);
        Assert.Equal("int", (await services.GetTypeAtPositionAsync(declaration))!.Value.Type.ToDisplayString());
        Assert.Equal("int", (await services.GetTypeAtPositionAsync(use))!.Value.Type.ToDisplayString());
        Assert.Empty(await services.GetDiagnosticsAsync());
        var hover = Assert.IsType<HoverInfo>(await services.GetHoverAsync(call));
        Assert.Contains("Echo", hover.Display);
        Assert.Equal(span, hover.Span);
        var definition = Assert.Single((await services.GetDefinitionAsync(call))!);
        Assert.Equal(api.IndexOf("Echo", StringComparison.Ordinal), definition.Span.Start);
        Assert.Equal(span, Assert.Single(await services.GetReferencesAsync(call, false)).Span);
        Assert.Equal(new RenameTarget(span, "Echo"), await services.PrepareRenameAsync(call));
        Assert.Equal(2, (await services.GetRenameLocationsAsync(call, "Double")).Length);
        Assert.Contains(await services.GetCompletionsAsync(call), item => item.Name == "Echo" && item.Kind == EditorSymbolKind.Function);
        var signature = Assert.Single((await services.GetSignatureHelpAsync(call + 5))!.Candidates);
        Assert.Equal("Echo", signature.Symbol.Name);
        Assert.Equal("x", Assert.Single(signature.Parameters).Name);
        Assert.Contains(await services.GetSemanticClassificationsAsync(), token => token.Span == span && token.Kind == ClassificationKind.Function);
        Assert.Contains(services.GetSyntaxClassifications(), token => token.Span.Start == 0 && token.Kind == ClassificationKind.DeclarationKeyword);
        Assert.Equal("Use", Assert.Single(Assert.Single(await services.GetDocumentSymbolsAsync()).Children).Symbol.Name);
        var hit = Assert.Single(await DocumentLanguageServices.GetWorkspaceSymbolsAsync(snapshot, "Echo", default));
        Assert.Equal(definition.Span, hit.Declaration.Span);
        var hint = Assert.Single(await services.GetInlayHintsAsync(new TextSpan(0, source.Length)));
        Assert.Equal(new InlayHint(source.IndexOf("answer", StringComparison.Ordinal) + "answer".Length, "int"), hint);
        Assert.Empty(await services.GetInlayHintsAsync(span));
    }
}
