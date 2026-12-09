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
    public async Task TaskCompletionOperationsDependOnAccessibleWritableValuesInScope()
    {
        const string source = """
            namespace Jobs;
            struct Job {
                public static void operator resolve(Job& job, int value) {}
                public static void operator reject(Job& job, int error) {}
            }
            void Work(Job job) { resolve(job, 1); }
            int Other(int value) { return value; }
            int Read(readonly Job& input, int count) { return count; }
            void SameName(Job job, int resolve, int reject) { resolve(job, 2); reject(job, 3); }
            void Callable(Job job, function void(int)* resolve, function void(int)* reject) {
                resolve(job, 4); reject(job, 5); (resolve)(6); (reject)(7);
            }
            """;
        using var directory = new WorkspaceTestDirectory();
        directory.WriteProject("Jobs", "static-library", sources: [("main.xe", source)]);
        using var workspace = directory.CreateWorkspace("Jobs");
        var snapshot = workspace.CurrentSnapshot;
        var services = new DocumentLanguageServices(snapshot, Assert.Single(snapshot.Documents).Id);
        Assert.Empty(await services.GetDiagnosticsAsync());
        var withTarget = await services.GetCompletionsAsync(source.IndexOf("resolve(job", StringComparison.Ordinal));
        Assert.Contains(withTarget, c => c.Name == "resolve" && c.Detail == "void operator resolve(Job& job, int value)");
        Assert.Contains(withTarget, c => c.Name == "reject" && c.Detail == "void operator reject(Job& job, int error)");
        foreach (var (at, type) in new[] { ("resolve(job, 2)", "int"), ("resolve(job, 4)", "function void(int)*") })
        {
            var both = await services.GetCompletionsAsync(source.IndexOf(at, StringComparison.Ordinal));
            foreach (string name in new[] { "resolve", "reject" })
            {
                Assert.Contains(both, item => item.Name == name && item.Detail == $"{type} {name}");
                Assert.Contains(both, item => item.Name == name && item.Detail.StartsWith($"void operator {name}(", StringComparison.Ordinal));
            }
        }
        foreach (var at in new[] { "value;", "count;" })
            Assert.DoesNotContain(await services.GetCompletionsAsync(source.IndexOf(at, StringComparison.Ordinal)),
                item => item.Name is "resolve" or "reject");
    }

    [Fact]
    public async Task StructuralImplementationsRequireTheEntireTemplateAndItsMemberAccess()
    {
        const string source = """
            namespace Shapes;
            template Shape { int Read(); bool Valid(); }
            struct Good { public int Read() { return 1; } public bool Valid() { return true; } }
            struct Partial { public int Read() { return 1; } }
            struct Wrong { public bool Read() { return true; } public bool Valid() { return true; } }
            struct Hidden { private int Read() { return 1; } public bool Valid() { return true; } }
            struct Box<T> { public T Value; public T Read() { return move Value; } public bool Valid() { return true; } }
            int Apply<T>(T value) where T : Shape { return value.Read(); }
            int Use(Good value) { return Apply<Good>(value); }
            int UseBox(Box<int> value) { return Apply<Box<int>>(value); }
            void WitnessWrongResult(Box<bool> ignored) {}
            """;
        using var directory = new WorkspaceTestDirectory();
        directory.WriteProject("Shapes", "static-library", sources: [("main.xe", source)]);
        using var workspace = directory.CreateWorkspace("Shapes");
        var snapshot = workspace.CurrentSnapshot;
        var services = new DocumentLanguageServices(snapshot, Assert.Single(snapshot.Documents).Id);
        Assert.Empty(await services.GetDiagnosticsAsync());
        var types = await services.GetImplementationsAsync(source.IndexOf("Shape {", StringComparison.Ordinal));
        Assert.Equal(new[] { source.IndexOf("Good {", StringComparison.Ordinal), source.IndexOf("Box<T>", StringComparison.Ordinal) },
            types.Select(t => t.Span.Start).Order());
        var members = new[] { source.IndexOf("Read() {", StringComparison.Ordinal),
            source.IndexOf("Read() {", source.IndexOf("Box<T>", StringComparison.Ordinal), StringComparison.Ordinal) };
        foreach (int at in new[] { source.IndexOf("Read();", StringComparison.Ordinal), source.LastIndexOf("value.Read", StringComparison.Ordinal) + 6 })
            Assert.Equal(members, (await services.GetImplementationsAsync(at)).Select(t => t.Span.Start).Order());
    }

    [Theory]
    [InlineData("namespace Demo; struct Holder { public static int Value; }", "static", "      ", "Value")]
    [InlineData("namespace Demo; interface Left {} interface TopX {} void Use<T>(T& arg) where T : Left {}", ": Left", ": TopX", "Use")]
    public async Task WorkspaceSymbolFieldsRemainEqualForModifierAndConstraintOnlyChanges(
        string original, string before, string after, string search)
    {
        async Task<(string, string, EditorSymbolKind, TextSpan)> Inspect(string source)
        {
            using var directory = new WorkspaceTestDirectory();
            directory.WriteProject("Demo", "static-library", sources: [("main.xe", source)]);
            using var workspace = directory.CreateWorkspace("Demo");
            var snapshot = workspace.CurrentSnapshot;
            var services = new DocumentLanguageServices(snapshot, Assert.Single(snapshot.Documents).Id);
            Assert.Empty(await services.GetDiagnosticsAsync());
            var match = Assert.Single(await DocumentLanguageServices.GetWorkspaceSymbolsAsync(snapshot, search, default));
            return (match.Name, match.QualifiedName, match.EditorKind, match.Declaration.Span);
        }
        Assert.Equal(await Inspect(original), await Inspect(original.Replace(before, after, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task MemberImplementationsRespectClosedReceiverForMethodPropertyAndIndexer()
    {
        const string source = """
            namespace Views;
            interface Read<T> { T Get(); T Current { get; } T this[int key] { get; } }
            struct Numbers : Read<int> { public int Get() { return 1; } public int Current { get { return 1; } } public int this[int key] { get { return key; } } }
            struct Flags : Read<bool> { public bool Get() { return true; } public bool Current { get { return true; } } public bool this[int key] { get { return true; } } }
            int Use(Read<int>& value) { return value.Get() + value.Current + value[0]; }
            """;
        using var directory = new WorkspaceTestDirectory();
        directory.WriteProject("Views", "static-library", sources: [("main.xe", source)]);
        using var workspace = directory.CreateWorkspace("Views");
        var snapshot = workspace.CurrentSnapshot;
        var services = new DocumentLanguageServices(snapshot, Assert.Single(snapshot.Documents).Id);
        Assert.Empty(await services.GetDiagnosticsAsync());
        foreach (var (use, name) in new[] { ("value.Get", "Get"), ("value.Current", "Current"), ("value[0]", "this") })
        {
            int at = source.IndexOf(use, StringComparison.Ordinal) + (name == "this" ? 5 : 6);
            var closed = Assert.Single(await services.GetImplementationsAsync(at));
            Assert.Equal(source.IndexOf(name, source.IndexOf("struct Numbers", StringComparison.Ordinal), StringComparison.Ordinal), closed.Span.Start);
            Assert.Equal(2, (await services.GetImplementationsAsync(source.IndexOf(name, StringComparison.Ordinal))).Length);
        }
    }

    [Fact]
    public async Task ClosedInterfaceImplementationMatchesRepeatedAndNestedTypeArguments()
    {
        const string source = """
            namespace Demo;
            interface Pair<A, B> {}
            interface Marker {}
            struct Marked : Marker {}
            struct Box<T> { public T Value; }
            struct Both<T> : Pair<T, T> {}
            struct Restricted<T> : Pair<T, T> where T : Marker {}
            struct Wrapped<T> : Pair<Box<T>, T> {}
            struct Mixed : Pair<int, bool> {}
            void Use(Pair<Box<int>, int>& wrapped, Pair<int, int>& both, Pair<int, bool>& mixed) {}
            void Check(Pair<Marked, Marked>& value) {}
            """;
        using var directory = new WorkspaceTestDirectory();
        directory.WriteProject("Demo", "static-library", sources: [("main.xe", source)]);
        using var workspace = directory.CreateWorkspace("Demo");
        var snapshot = workspace.CurrentSnapshot;
        var services = new DocumentLanguageServices(snapshot, Assert.Single(snapshot.Documents).Id);
        Assert.Empty(await services.GetDiagnosticsAsync());
        async Task<string[]> Find(string occurrence)
        {
            var targets = await services.GetImplementationsAsync(source.IndexOf(occurrence, StringComparison.Ordinal));
            return targets.Select(target => source.Substring(target.Span.Start, target.Span.Length)).Order().ToArray();
        }
        Assert.Equal(["Both", "Mixed", "Restricted", "Wrapped"], await Find("Pair<A"));
        Assert.Equal(["Wrapped"], await Find("Pair<Box<int>"));
        Assert.Equal(["Both"], await Find("Pair<int, int>"));
        Assert.Equal(["Mixed"], await Find("Pair<int, bool>&"));
        Assert.Equal(["Both", "Restricted"], await Find("Pair<Marked"));
        var ns = Assert.Single(await services.GetDocumentSymbolsAsync());
        Assert.Equal("Restricted<T> where T : Marker", Assert.Single(ns.Children, child => child.Symbol.Name == "Restricted").Detail);
    }

    [Fact]
    public async Task FileAliasBeforeItsTargetNamespaceRetainsAnIndependentOutlineRange()
    {
        const string source = "using View = Demo.I;\nnamespace Demo;\npublic interface I { int Read(); }";
        using var directory = new WorkspaceTestDirectory();
        directory.WriteProject("Demo", "static-library", sources: [("main.xe", source)]);
        using var workspace = directory.CreateWorkspace("Demo");
        var snapshot = workspace.CurrentSnapshot;
        var document = Assert.Single(snapshot.Documents);
        var outline = await new DocumentLanguageServices(snapshot, document.Id).GetDocumentSymbolsAsync();
        var alias = Assert.Single(outline, item => item.Symbol.Name == "View");
        var ns = Assert.Single(outline, item => item.Symbol.Name == "Demo");
        Assert.Equal(source.IndexOf("View", StringComparison.Ordinal), alias.Selection.Start);
        Assert.True(alias.Span.End <= ns.Span.Start);
        Assert.Contains(ns.Children, item => item.Symbol.Name == "I");
    }
    [Fact]
    public void InaccessibleFieldDiagnosticPreservesTheDeclaredAccessModifier()
    {
        const string source = "struct Base { protected int Hidden; } " +
            "struct Derived : Base { public int Read() { return Hidden; } } " +
            "int Bad(Base value) { return value.Hidden; }";
        var compilation = Xenon.Compiler.Compilation.Create(SourceText.From(source));
        var error = Assert.Single(compilation.Diagnostics, diagnostic => diagnostic.Id == "XE2004");
        Assert.Equal("field 'Hidden' is protected in struct 'Base'", error.Message);
        Assert.Equal(source.LastIndexOf("Hidden", StringComparison.Ordinal), error.Location.Span.Start);
    }

    [Fact]
    public async Task TypeDefinitionUsesTheResultOfAnIndirectFieldCall()
    {
        const string source = "struct Product {} struct Factory { public function Product(int) Create; } " +
            "Product Run(Factory api) { return api.Create(0); }";
        using var directory = new WorkspaceTestDirectory();
        directory.WriteProject("App", "static-library", sources: [("main.xe", source)]);
        using var workspace = directory.CreateWorkspace();
        var snapshot = workspace.CurrentSnapshot;
        var document = snapshot.Documents.Single();
        var service = new DocumentLanguageServices(snapshot, document.Id);
        var locations = await service.GetDefinitionAsync(source.LastIndexOf("Create", StringComparison.Ordinal), typeDefinition: true);
        Assert.Equal(new TextSpan(7, 7), Assert.Single(locations!).Span);
    }

    [Fact]
    public async Task ConstructorProviderCastAndFieldListsPreserveDistinctArgumentRanges()
    {
        const string source = """
            allocator Pool {
                +Pool(nuint size, nuint alignment) { return malloc(size, alignment); }
                -Pool(void* block) { free(block); }
            }
            struct Item {
                public int Left;
                public bool Right;
                public @Item(Pool* pool) {}
                public Item(int n) {}
                public static int operator explicit(readonly Item& item) { return item.Left; }
            }
            struct Optional { public int First; private int Hidden = 2; }
            void Run(Pool* pool, Item original) {
                var item = new( pool ) Item(1);
                var pair = Item { 3, true };
                var limited = Optional { 1 };
                var n = cast<int>(original);
                delete(item);
            }
            """;
        using var directory = new WorkspaceTestDirectory();
        directory.WriteProject("App", "static-library", sources: [("main.xe", source)]);
        using var workspace = directory.CreateWorkspace();
        var snapshot = workspace.CurrentSnapshot;
        var document = snapshot.Documents.Single();
        var allocation = Assert.Single(SyntaxNavigator.DescendantNodesAndSelf(document.SyntaxTree.Root).OfType<NewExpressionSyntax>());
        Assert.Equal(source.IndexOf("new(", StringComparison.Ordinal) + 3, allocation.AllocatorOpenParenthesis!.Location.Span.Start);
        Assert.Equal(source.IndexOf(" ) Item", StringComparison.Ordinal) + 1, allocation.AllocatorCloseParenthesis!.Location.Span.Start);
        var services = new DocumentLanguageServices(snapshot, document.Id);
        foreach (var (prefix, display, parameter) in new[] {
            ("new( ", "@Item(Pool* pool)", 0), ("Item(1", "Item(int n)", 0),
            ("Item { 3, ", "Item { int Left, bool Right }", 1), ("Optional { ", "Optional { int First }", 0),
            ("cast<int>(", "int operator explicit(readonly Item& item)", 0) })
        {
            var result = Assert.IsType<SignatureResult>(await services.GetSignatureHelpAsync(
                source.LastIndexOf(prefix, StringComparison.Ordinal) + prefix.Length));
            Assert.Equal(display, result.Candidates[result.ActiveSignature].Display);
            Assert.Equal(parameter, result.ActiveParameter);
        }
    }

    [Fact]
    public async Task AwaitOperatorDeclarationAndAwaitExpressionHaveDistinctSemanticTokens()
    {
        const string source = """
            struct Result {
                public static void operator resolve(Result& self, int value) {}
                public static void operator reject(Result& self, int error) {}
                public static bool operator await(readonly Result& self, storage<int>& value, function void() next) { value = 1; return true; }
            }
            async Result Read(Result job) { return await job; }
            """;
        using var directory = new WorkspaceTestDirectory();
        directory.WriteProject("App", "static-library", sources: [("main.xe", source)]);
        using var workspace = directory.CreateWorkspace();
        var snapshot = workspace.CurrentSnapshot;
        var service = new DocumentLanguageServices(snapshot, snapshot.Documents.Single().Id);
        var tokens = await service.GetSemanticClassificationsAsync();
        var declaration = Assert.Single(tokens, t => t.Span == new TextSpan(source.IndexOf("await", StringComparison.Ordinal), 5));
        Assert.Equal(ClassificationKind.Method, declaration.Kind);
        Assert.Equal(ClassificationModifiers.Declaration | ClassificationModifiers.Definition | ClassificationModifiers.Static,
            declaration.Modifiers);
        var use = Assert.Single(tokens, t => t.Span == new TextSpan(source.LastIndexOf("await", StringComparison.Ordinal), 5));
        Assert.Equal(ClassificationKind.ValueKeyword, use.Kind);
        Assert.Equal(ClassificationModifiers.None, use.Modifiers);
    }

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
