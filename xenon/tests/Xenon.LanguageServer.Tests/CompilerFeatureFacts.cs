using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Mir.Analysis;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Semantics;
using Xenon.Compiler.Text;

namespace Xenon.LanguageServer.Tests;

public sealed partial class LanguageFixtureTests
{
    private static string[] GetCompilerFacts(Symbol? symbol, SyntaxNode[] enclosing, bool includeDocumentation = false,
        SemanticModel? model = null)
    {
        List<string> facts = [];
        if (enclosing.OfType<FunctionDeclarationSyntax>().LastOrDefault() is { } ownerDeclaration)
        {
            if (ownerDeclaration.IsExtern) facts.Add("extern-declaration");
            if (ownerDeclaration.IsExport) facts.Add("export-declaration");
        }
        if (model is not null && enclosing.OfType<CallExpressionSyntax>().LastOrDefault() is { } invocation &&
            model.GetSymbolInfo(invocation).IndirectCallableType is FunctionValueTypeSymbol)
            facts.Add("indirect-function-value-call");
        if (enclosing.OfType<LambdaExpressionSyntax>().Any(lambda => !lambda.Captures.IsEmpty))
            facts.Add("capturing-lambda");
        if (symbol is LocalVariableSymbol && model is not null &&
            SyntaxNavigator.DescendantNodesAndSelf(enclosing[0]).OfType<VariableDeclarationStatementSyntax>().Any(declaration =>
                declaration.Initializer is LambdaExpressionSyntax { Captures.IsEmpty: false } &&
                ReferenceEquals(model.GetDeclaredSymbol(declaration), symbol))) facts.Add("bound-capturing-lambda");
        if (symbol is FieldSymbol { IsThreadLocal: true }) facts.Add("thread-local-field");
        if (symbol is FieldSymbol { Accessibility: Accessibility.Protected }) facts.Add("protected-field");
        if (symbol is FunctionSymbol { IsExtern: true }) facts.Add("external-function");
        if (symbol is FunctionSymbol { IsExport: true }) facts.Add("exported-function");
        if (includeDocumentation && symbol?.Documentation.Summary is { } summary)
            facts.Add("documented:" + summary);
        if (symbol is FieldSymbol { ContainingType: StructTypeSymbol fieldOwner })
        {
            foreach (var method in fieldOwner.Methods.Concat(fieldOwner.Constructors)
                         .Concat(new[] { fieldOwner.Destructor }.OfType<FunctionSymbol>()))
                if (method.AllocationOperation != AllocationOperation.None || method.IsOperator ||
                    method.FunctionKind is FunctionKind.Constructor or FunctionKind.Destructor)
                    facts.Add("owner-member:" + method.ToDisplayString(SymbolDisplayFormat.Signature));
        }
        if (symbol is FunctionSymbol { DelegatesToThisConstructor: true }) facts.Add("delegates-to-this");
        if (symbol is SyntheticMemberSymbol) facts.Add("synthetic-member");
        void AddLibraryOrigin(string role, Symbol? boundSymbol)
        {
            if (boundSymbol?.GetOriginalDefinition() is { IsSourceDefined: false, Origin: { Kind: SymbolOriginKind.Library,
                    LibraryContentIdentity: { Length: > 0 }, LibrarySymbolKey: { Length: > 0 } key } })
                facts.Add(role + key);
        }

        AddLibraryOrigin("xelib:", symbol);
        if (model is not null && symbol is LocalVariableSymbol &&
            enclosing.OfType<VariableDeclarationStatementSyntax>().LastOrDefault() is { Initializer: CallExpressionSyntax initializer } declaration &&
            ReferenceEquals(model.GetDeclaredSymbol(declaration), symbol))
            AddLibraryOrigin("xelib-initializer:", model.GetSymbolInfo(initializer).Symbol);
        if (model is not null && enclosing.OfType<CallExpressionSyntax>().LastOrDefault() is { } call &&
            call.Arguments.Any(argument => ReferenceEquals(argument, enclosing[^1])))
            AddLibraryOrigin("xelib-argument:", model.GetSymbolInfo(call).Symbol);
        if (enclosing.OfType<NewExpressionSyntax>().LastOrDefault() is { } creation)
        {
            if (creation.IsArrayAllocation) facts.Add("array-allocation");
            if (creation.Allocator is not null) facts.Add("explicit-allocator");
        }
        if (symbol is FunctionSymbol { IsOverride: true, VTableSlot: not null })
            facts.Add("overrides-dispatch-slot");
        if (symbol is FunctionSymbol { ReferenceReturnOrigins: [{ Kind: ReferenceReturnOriginKind.Parameter,
                ParameterOrdinal: 0, FieldOrdinals.Length: 0 }] })
            facts.Add("reference-return-from-first-parameter");
        if (symbol is FunctionSymbol { ReturnType: PointerTypeSymbol, MirPointerReturnSummary: { } returned } &&
            returned.Roots.Count == 1 && returned.Roots.Single() is
                { Kind: MirReferenceOriginKind.RawPointee, HandleParameter: 0, Ordinal: 0, Path: "" })
            facts.Add("pointer-return-from-first-parameter");
        if (symbol is FunctionSymbol { ContainingSymbol: NamespaceSymbol owner } function &&
            owner.Functions.Any(other => other.Name == function.Name &&
                (other.TypeParameters.Length != function.TypeParameters.Length || other.Parameters.Length != function.Parameters.Length ||
                 other.Parameters.Zip(function.Parameters).Any(pair => !TypeIdentity.AreSame(pair.First.Type, pair.Second.Type)))))
            facts.Add("overloaded-namespace-function");
        if (symbol is StructTypeSymbol type)
        {
            if (type.IsAllocator) facts.Add("allocator-type");
            foreach (var kind in new[] { OperatorKind.Resolve, OperatorKind.Reject, OperatorKind.Await })
                if (type.Methods.Any(method => method.OperatorKind == kind && OperatorFacts.ProtocolSignatureError(method) is null))
                    facts.Add("protocol-" + kind.ToString().ToLowerInvariant());
        }
        return facts.ToArray();
    }

    [Theory]
    [InlineData("struct Result { public int Value; }", "Result", "protocol-resolve")]
    [InlineData("struct Owner { public int Get() { return 0; } }", "Get", "overrides-dispatch-slot")]
    [InlineData("int Pick(int value) { return value; }", "Pick", "overloaded-namespace-function")]
    [InlineData("struct Item {} void F() { var p = new Item(); delete(p); }", "new", "explicit-allocator")]
    [InlineData("struct Item {} void F() { var p = new Item(); delete(p); }", "new", "array-allocation")]
    [InlineData("struct Box { public static int Cached; }", "Cached", "thread-local-field")]
    [InlineData("struct Item { public int Count; }", "Count", "owner-member:~Item()")]
    [InlineData("struct Item { public int Count; } struct Other { public ~Other() {} }", "Count", "owner-member:~Other()")]
    public void OrdinaryDeclarationsCannotProveSpecializedFeatures(string source, string spelling, string fact)
    {
        var tree = SyntaxTree.Parse(SourceText.From(source));
        var model = Xenon.Compiler.Compilation.Create([tree]).GetSemanticModel(tree);
        var token = Assert.Single(tree.Tokens, token => token.Text == spelling);
        int position = token.Location.Span.Start;
        var enclosing = SyntaxNavigator.DescendantNodesAndSelf(tree.Root).Where(node =>
            SyntaxNavigator.GetSpan(node) is var span && span.Start <= position && position < span.End).ToArray();
        var resolved = model.GetEditorSymbolAtPosition(tree, position);
        Assert.DoesNotContain(fact, GetCompilerFacts(resolved?.Symbol, enclosing, model: model));
    }
}
