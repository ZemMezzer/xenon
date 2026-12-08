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
    public async Task InlayHintsDistinguishShadowedLocalsAndResolveTypesFromAnotherDocument()
    {
        const string api = "namespace App; public struct Value {} public Value Make() { return Value(); }";
        const string source = """
            namespace App;
            void Read(function Value()* callback) {
                var copy = Make();
                { var copy = 42; }
                var pointer = callback;
                var pending = ;
            }
            """;
        using var directory = new WorkspaceTestDirectory();
        directory.WriteProject("App", "static-library", sources: [("api.xe", api), ("read.xe", source)]);
        using var workspace = directory.CreateWorkspace();
        var snapshot = workspace.CurrentSnapshot;
        var document = snapshot.Documents.Single(doc => doc.EffectiveText.Text == source);
        var service = new DocumentLanguageServices(snapshot, document.Id);
        var hints = await service.GetInlayHintsAsync(new TextSpan(0, source.Length));
        Assert.Equal(3, hints.Length);
        foreach (var (declaration, type) in new[] { ("copy = Make", "Value"), ("copy = 42", "int"),
                     ("pointer = callback", "function Value()*") })
        {
            int start = source.IndexOf(declaration, StringComparison.Ordinal);
            var symbol = (await service.GetSymbolAtPositionAsync(start))!.Value.Symbol;
            var local = Assert.IsType<Xenon.Compiler.Semantics.Symbols.LocalVariableSymbol>(symbol);
            Assert.Equal(type, local.Type.ToDisplayString());
            Assert.Contains(new InlayHint(start + local.Name.Length, type), hints);
        }
    }

    [Fact]
    public async Task ClassificationUsesResolvedImportPathsAndMarksOnlyWrittenOccurrences()
    {
        const string source = """
            using A.B;
            using Counter = A.B.Box;
            namespace App;
            #if UNUSED_FEATURE
            int Hidden() { return 12; }
            #endif
            A.B.Box Identity(A.B.Box x) { return x; }
            readonly struct Meter { public int Reading { get { return 1; } } }
            int Read(Meter m) { return m.Reading; }
            int Alloc(int allocator) { return allocator; }
            int F(int n) { var copy = n; copy += 0x2u; return copy; }
            """;
        using var directory = new WorkspaceTestDirectory();
        directory.WriteProject("Lib", "static-library", sources: [("box.xe", "namespace A.B; public struct Box {}")]);
        directory.WriteProject("App", "static-library", ["../Lib/Lib.xeproj"], ("main.xe", source));
        using var workspace = directory.CreateWorkspace();
        var snapshot = workspace.CurrentSnapshot;
        var document = Assert.Single(snapshot.RootProject.Documents);
        var services = new DocumentLanguageServices(snapshot, document.Id);
        var tokens = await services.GetSemanticClassificationsAsync();
        Assert.Contains(await services.GetDiagnosticsAsync(),
            diagnostic => diagnostic.Id == Xenon.Compiler.Diagnostics.DiagnosticIds.InvalidOperatorOperands);
        ClassifiedSpan At(int position) => Assert.Single(tokens, token => token.Span.Start == position);
        Assert.Equal(ClassificationKind.Namespace, At(source.IndexOf("A.B", StringComparison.Ordinal)).Kind);
        Assert.Equal(ClassificationKind.Namespace, At(source.IndexOf("B;", StringComparison.Ordinal)).Kind);
        Assert.Equal(ClassificationKind.Type, At(source.IndexOf("Counter", StringComparison.Ordinal)).Kind);
        int qualified = source.IndexOf("A.B.Box Identity", StringComparison.Ordinal);
        Assert.Equal(ClassificationKind.Namespace, At(qualified).Kind);
        Assert.Equal(ClassificationKind.Namespace, At(qualified + 2).Kind);
        Assert.Equal(ClassificationKind.Parameter, At(source.IndexOf("allocator", StringComparison.Ordinal)).Kind);
        Assert.Equal(ClassificationKind.Parameter, At(source.LastIndexOf("allocator", StringComparison.Ordinal)).Kind);
        foreach (string name in new[] { "Meter", "Reading" })
        {
            Assert.True(At(source.IndexOf(name, StringComparison.Ordinal)).Modifiers.HasFlag(ClassificationModifiers.Readonly));
            Assert.True(At(source.LastIndexOf(name, StringComparison.Ordinal)).Modifiers.HasFlag(ClassificationModifiers.Readonly));
        }
        Assert.Equal(ClassificationKind.Macro, At(source.IndexOf("#if", StringComparison.Ordinal)).Kind);
        Assert.DoesNotContain(tokens, item => source.AsSpan(item.Span.Start, item.Span.Length).SequenceEqual("Hidden"));
        var write = At(source.IndexOf("copy +=", StringComparison.Ordinal));
        Assert.Equal(ClassificationKind.Variable, write.Kind);
        Assert.True(write.Modifiers.HasFlag(ClassificationModifiers.Modification));
        Assert.False(At(source.LastIndexOf("copy", StringComparison.Ordinal)).Modifiers.HasFlag(ClassificationModifiers.Modification));
        Assert.Equal(ClassificationKind.Number, At(source.IndexOf("0x2u", StringComparison.Ordinal)).Kind);
        Assert.Equal(ClassificationKind.Operator, At(source.IndexOf("+=", StringComparison.Ordinal)).Kind);
        Assert.All(tokens.Zip(tokens.Skip(1)), pair => Assert.True(pair.First.Span.End <= pair.Second.Span.Start));
        Assert.Equal(EditorSymbolKind.Unclassified,
            EditorSymbolClassifier.GetKind(new Xenon.Compiler.Semantics.Symbols.ErrorSymbol()));
    }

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
        Assert.Equal("Echo", signature.Symbol?.Name);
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
