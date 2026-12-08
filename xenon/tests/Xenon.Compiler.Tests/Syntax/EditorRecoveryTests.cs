using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Diagnostics;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;
using Xunit;

namespace Xenon.Compiler.Tests.Syntax;

public sealed class EditorRecoveryTests
{
    [Fact]
    public void TraversalVisitsMethodBodyOnceAndPreservesOptionalModifierTokens()
    {
        const string source = "namespace A; struct Box { protected internal int Read() { var value = 1; return value; } }";
        var tree = SyntaxTree.Parse(SourceText.From(source));
        var nodes = SyntaxNavigator.DescendantNodesAndSelf(tree.Root);
        Assert.Single(nodes.OfType<VariableDeclarationStatementSyntax>());
        var tokens = SyntaxNavigator.GetTokens(tree.Root).ToArray();
        Assert.Single(tokens, token => token.Kind == SyntaxKind.InternalKeyword);
        Assert.Equal(2, tokens.Count(token => token.Text == "value"));
    }

    [Fact]
    public void MissingMemberPointsToInsertionAndPreservesDistinctRecoveryDiagnostics()
    {
        const string source = "namespace A; struct Box {} void F(Box b) { b.\r\nBox Next() { return Box(); }";
        var compilation = Compilation.Create(SourceText.From(source));
        var expected = Assert.Single(compilation.Diagnostics, d => d.Message.Contains("'IdentifierToken' before the following declaration"));
        Assert.Equal(new TextSpan(source.IndexOf("b.", StringComparison.Ordinal) + 2, 0), expected.Location.Span);
        Assert.Equal(DiagnosticIds.UnexpectedToken, expected.Id);
        Assert.All(compilation.Diagnostics.Where(d => d.Id == DiagnosticIds.UnexpectedToken),
            diagnostic => Assert.Equal(expected.Location.Span, diagnostic.Location.Span));
        var incomplete = Compilation.Create(SourceText.From("namespace A; void F() { if ("));
        Assert.Equal(incomplete.Diagnostics.Length, incomplete.Diagnostics.Select(d => (d.Location, d.Id, d.Message)).Distinct().Count());
        Assert.Contains(incomplete.Diagnostics, d => d.Message.Contains("CloseParenthesisToken"));
        Assert.Contains(incomplete.Diagnostics, d => d.Message.Contains("CloseBraceToken"));
    }

    [Theory]
    [InlineData("T Next<T>(T arg) { return arg; }", "T")]
    [InlineData("Item* Next(Item* arg) { return arg; }", "Item*")]
    [InlineData("Audit.Item Next(Audit.Item arg) { return arg; }", "Audit.Item")]
    [InlineData("Box<Item> Next(Box<Item> arg) { return arg; }", "Box<Item>")]
    public void RecoveryPreservesTheFullSiblingSignature(string nextSource, string returnType)
    {
        string source = "namespace Audit; struct Item {} struct Box<T> {} void Broken(Item item) { item.\n" + nextSource;
        var compilation = Compilation.Create(SourceText.From(source));
        Assert.True(compilation.HasErrors);
        var tree = Assert.Single(compilation.SyntaxTrees);
        var next = Assert.Single(tree.Root.Members.OfType<FunctionDeclarationSyntax>(),
            function => function.IdentifierToken.Text == "Next");
        Assert.Equal(returnType, tree.Source.GetText(SyntaxNavigator.GetSpan(next.ReturnType)));
        Assert.IsType<FunctionSymbol>(compilation.GetSemanticModel(tree).GetDeclaredSymbol(next));
    }

    [Fact]
    public void ProductWithACallRemainsAnExpressionStatement()
    {
        var compilation = Compilation.Create(SourceText.From(
            "namespace A; int F() { return 1; } int Test(int a) { a * F(); return a * F(); }"));
        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics));
        var test = Assert.Single(compilation.SyntaxTrees).Root.Members.OfType<FunctionDeclarationSyntax>().Last();
        var statement = Assert.IsType<ExpressionStatementSyntax>(test.Body!.Statements[0]);
        Assert.IsType<BinaryExpressionSyntax>(statement.Expression);
    }

    [Theory]
    [InlineData("item.")]
    [InlineData("var v = new")]
    public void RecoveryDoesNotConsumeTheUnqualifiedReturnTypeOfTheNextFunction(string fragment)
    {
        string source = "namespace App; struct Item { } void Broken(Item item) { " + fragment +
            "\nItem Next(Item result) { return result; }";
        Compilation compilation = Compilation.Create(SourceText.From(source));
        Assert.True(compilation.HasErrors);
        FunctionDeclarationSyntax next = Assert.Single(Assert.Single(compilation.SyntaxTrees).Root.Members
            .OfType<FunctionDeclarationSyntax>(), declaration => declaration.IdentifierToken.Text == "Next");
        var function = Assert.IsType<FunctionSymbol>(compilation.SemanticModel.GetDeclaredSymbol(next));
        Assert.Equal("Item", function.ReturnType.Name);
    }

    [Theory]
    [InlineData("namespace App.;")]
    [InlineData("using Alias = ; namespace App;")]
    [InlineData("using Missing.\nnamespace App;")]
    public void IncompleteHeadersPreserveTheBodyAndTheErrorType(string header)
    {
        string source = header + " int Intact(int arg) { using var x = ; return arg; }";
        Compilation compilation = Compilation.Create(SourceText.From(source));
        Assert.True(compilation.HasErrors);
        SyntaxTree tree = Assert.Single(compilation.SyntaxTrees);
        var model = compilation.GetSemanticModel(tree);
        var function = Assert.IsType<FunctionSymbol>(model.GetDeclaredSymbol(tree.Root.Members.Single()));
        Assert.Same(Assert.Single(function.Parameters),
            model.GetSymbolInfoAtPosition(source.LastIndexOf("arg", StringComparison.Ordinal)).Symbol);
        var missing = Assert.Single(SyntaxNavigator.DescendantNodesAndSelf(tree.Root).OfType<MissingExpressionSyntax>());
        Assert.IsType<ErrorTypeSymbol>(model.GetTypeInfo(missing).Type);
    }

    [Theory]
    [InlineData("item.")]
    [InlineData("var v = new")]
    [InlineData("unique<")]
    [InlineData("var v = new Item(")]
    [InlineData("using var v =")]
    [InlineData("var v = new(item.")]
    [InlineData("switch (1) { case 1: item.")]
    public void MissingDelimitersLeaveTheFollowingDeclarationAvailableForBinding(string fragment)
    {
        string source = "namespace App; struct Item { } void Broken(Item item) { " + fragment +
            "\npublic int Next(int count) { return count; }";
        Compilation compilation = Compilation.Create(SourceText.From(source));
        Assert.True(compilation.HasErrors);
        SyntaxTree tree = Assert.Single(compilation.SyntaxTrees);
        Assert.NotEmpty(tree.Diagnostics);
        FunctionDeclarationSyntax[] functions = tree.Root.Members.OfType<FunctionDeclarationSyntax>().ToArray();
        Assert.Collection(functions, broken => Assert.True(broken.Body!.CloseBraceToken.IsMissing), next =>
        {
            var symbol = Assert.IsType<FunctionSymbol>(compilation.SemanticModel.GetDeclaredSymbol(next));
            Assert.Equal("Next", symbol.Name);
            Assert.Equal(Accessibility.Public, symbol.Accessibility);
            var parameter = Assert.Single(symbol.Parameters);
            Assert.Same(parameter, compilation.GetSemanticModel(tree).GetSymbolInfoAtPosition(
                source.LastIndexOf("count", StringComparison.Ordinal)).Symbol);
        });
    }
}
