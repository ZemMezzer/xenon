using Xenon.CodeGen.LLVM;
using Xenon.Compiler.Diagnostics;
using Xenon.Compiler.Libraries;
using Xenon.Compiler.Mir;
using Xenon.Compiler.Semantics;
using Xenon.Compiler.Semantics.Binding;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;
using Xunit;

namespace Xenon.Compiler.Tests.Semantics;

public sealed class ExtensionFunctionTests
{
    private static Compilation Compile(params string[] files) =>
        Compilation.Create(files.Select((file, index) => SourceText.From(file, $"file{index}.xe")).ToArray());

    private static void Valid(Compilation compilation) =>
        Assert.False(compilation.HasErrors, string.Join(Environment.NewLine, compilation.Diagnostics));

    [Theory]
    [InlineData("void F(int a, this int b) {}", "first parameter")]
    [InlineData("void F(this this int x) {}", "duplicate")]
    [InlineData("void F(this int a, this int b) {}", "duplicate")]
    [InlineData("struct S { void F(this int v) {} }", "free function")]
    [InlineData("struct S { static void F(this int v) {} }", "free function")]
    [InlineData("static struct S { public static void F(this int v) {} }", "free function")]
    [InlineData("struct S<T> { public static void F(this T v) {} }", "free function")]
    [InlineData("struct Outer { struct Inner { void F(this int v) {} } }", "free function")]
    [InlineData("interface I { void F(this int v); }", "free function")]
    [InlineData("template I { void F(this int v); }", "free function")]
    [InlineData("struct S { public S(this int v) {} }", "free function")]
    [InlineData("struct S { public ~S(this int v) {} }", "free function")]
    [InlineData("struct S { public static S operator +(this S a, S b) { return a; } }", "free function")]
    public void InvalidModifier(string source, string message)
    {
        var c = Compile("namespace N; " + source);
        Assert.Contains(c.Diagnostics, d => d.Message.Contains(message));
        Assert.Empty(c.SemanticModel.GlobalNamespace.Namespaces.Single().FindExtensions("F"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("namespace ;")]
    [InlineData("namespace N.;")]
    public void ExtensionRequiresAnExplicitNamedNamespace(string prefix)
    {
        var c = Compile(prefix + " public int F(this int v) { return v; }");
        Assert.Contains(c.Diagnostics, d => d.Id == DiagnosticIds.ModifierNotAllowed && d.Message.Contains("named namespace"));
        Assert.DoesNotContain(c.SemanticModel.Functions, f => f.Symbol.IsExtension);
    }

    [Fact]
    public void MarkerDoesNotDistinguishSignatures() =>
        Assert.Contains(Compile("namespace N; void F(this int a) {} void F(int b) {}").Diagnostics,
            d => d.Id is DiagnosticIds.InvalidOverload or DiagnosticIds.DuplicateDeclaration);

    [Theory]
    [InlineData("struct Outer { static struct Inner { public static int F(this int v) { return v; } } int G(this int v) { return v; } }")]
    [InlineData("enum Outer { A, int F(this int v) { return v; } public static int G(this int v) { return v; } }")]
    public void RecoveryKeepsTypeMembersOutOfTheNamespaceIndex(string outer)
    {
        var c = Compile("namespace N; " + outer + " int H(this int v) { return v; }");
        Assert.Contains(c.Diagnostics, d => d.Message.Contains("free functions within a named namespace"));
        var ns = Assert.Single(c.SemanticModel.GlobalNamespace.Namespaces);
        Assert.Empty(ns.FindExtensions("F"));
        Assert.Empty(ns.FindExtensions("G"));
        Assert.Single(ns.FindExtensions("H"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("using E;")]
    public void IncompleteArrayMethodRetainsItsOwnCandidate(string imports)
    {
        var c = Compile("namespace E; public int GetLength(this int[] xs, char d) { return 1; }",
            imports + " namespace N; int Run(int[] xs) { return xs.GetLength(");
        var tree = c.SyntaxTrees.Last();
        var run = Assert.Single(tree.Root.Members.OfType<FunctionDeclarationSyntax>());
        var statement = Assert.IsType<ReturnStatementSyntax>(Assert.Single(run.Body!.Statements));
        var call = Assert.IsType<CallExpressionSyntax>(statement.Expression);
        var info = c.GetSemanticModel(tree).GetSymbolInfo(call);
        Assert.Equal(CandidateReason.Incomplete, info.CandidateReason);
        Assert.IsType<SyntheticMemberSymbol>(Assert.Single(info.CandidateSymbols));
    }

    [Theory]
    [InlineData("")]
    [InlineData("using E;")]
    public void InstanceMethodSuppliesContextEvenWhenAnExtensionIsImported(string imports)
    {
        var c = Compile("namespace E; public int Apply<T>(this T v, function int(char)* f) { return f('a'); }",
            imports + """
            namespace N;
            struct S { public int Apply(function int(int)* f) { return f(2); } }
            int F(char c) { return 1; }
            int F(int n) { return n; }
            int Run(S s) { return s.Apply(&F); }
            """);
        Valid(c);
        var result = (BoundReturnStatement)c.SemanticModel.Functions.Single(f => f.Symbol.Name == "Run").Body.Statements.Single();
        Assert.IsType<BoundMethodCallExpression>(result.Expression);
    }

    [Fact]
    public void OverloadedFunctionAddressUsesTheSelectedTierForReceiverAndArgument()
    {
        var c = Compile("""
            namespace E;
            public int Apply(this char x, function int(char)* f) { return f(x); }
            public int Invoke(this function int(char)* f) { return f('a'); }
            """, """
            using E;
            namespace N;
            int Apply(this int x, function int(int)* f) { return f(x); }
            int Invoke(this function int(int)* f) { return f(0); }
            int F(char c) { return 1; }
            int F(int n) { return 2; }
            int Local(int v) { return v.Apply(&F); }
            int Imported(char v) { return v.Apply(&F); }
            int Receiver() { return (&F).Invoke(); }
            """);
        Valid(c);
        foreach (var (caller, expectedNamespace) in new[] { ("Local", "N"), ("Imported", "E"), ("Receiver", "N") })
        {
            var result = (BoundReturnStatement)c.SemanticModel.Functions.Single(f => f.Symbol.Name == caller).Body.Statements.Single();
            Assert.Equal(expectedNamespace, Assert.IsType<BoundCallExpression>(result.Expression).Function.ContainingNamespace.Name);
        }
    }

    [Fact]
    public void ApplicableMembersAndNamespacesWinInOrder()
    {
        const string library = "namespace E; public int Read(this int v) { return 100; } public int Read(this char v) { return 200; }";
        const string app = """
            using E; using E;
            namespace N;
            struct Base { public int Read(int x) { return x; } }
            struct S : Base { }
            int Read(this int x) { return x; }
            int Read(this S v, char c) { return 2; }
            int Own(S s) { return s.Read(1); }
            int LocalMethod(S s) { return s.Read('a'); }
            int LocalFunction(int x) { return x.Read(); }
            int Imported(char x) { return x.Read(); }
            """;
        foreach (var c in new[] {Compile(library, app), Compile(app, library)})
        {
            Valid(c);
            BoundExpression Result(string name) => ((BoundReturnStatement)c.SemanticModel.Functions
                .Single(f => f.Symbol.Name == name).Body.Statements.Single()).Expression!;
            Assert.Equal("Base", Assert.IsType<BoundMethodCallExpression>(Result("Own")).Method.ContainingType!.Name);
            Assert.Equal("N", Assert.IsType<BoundCallExpression>(Result("LocalMethod")).Function.ContainingNamespace.Name);
            Assert.Equal("N", Assert.IsType<BoundCallExpression>(Result("LocalFunction")).Function.ContainingNamespace.Name);
            Assert.Equal("E", Assert.IsType<BoundCallExpression>(Result("Imported")).Function.ContainingNamespace.Name);
        }
    }

    [Theory]
    [InlineData("using A; using B;")]
    [InlineData("using B; using A;")]
    public void ImportedAmbiguityNamesBothSignatures(string imports)
    {
        const string a = "namespace A; public int F(this int v) { return v; }";
        const string b = "namespace B; public int F(this int v) { return v; }";
        var c = Compile(b, imports + " namespace N; int Test(int v) { return v.F(); }", a);
        var diagnostic = Assert.Single(c.Diagnostics);
        Assert.Contains("A.F(", diagnostic.Message);
        Assert.Contains("B.F(", diagnostic.Message);
        Valid(Compile(a, b, imports + " namespace N; int Test(int v) { return A.F(v) + B.F(v); }"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("using Facade;")]
    [InlineData("using Root;")]
    [InlineData("using Alias = Root.Extensions;")]
    public void ImportsAreFileLocalExactAndNontransitive(string imports)
    {
        var c = Compile("namespace Root.Extensions; public int F(this int v) { return v; }",
            "using Root.Extensions; namespace Facade;", "using Root.Extensions; namespace App;",
            imports + " namespace App; int Test(int v) { return v.F(); }");
        Assert.True(c.HasErrors);
    }

    [Fact]
    public void NormalFunctionIsExcludedAndAccessIsLexical()
    {
        Assert.True(Compile("namespace N; int F(int x) { return x; } int Test(int x) { return x.F(); }").HasErrors);
        Assert.Contains(Compile("namespace E; private int F(this int v) { return v; }",
            "using E; namespace N; int Test(int v) { return v.F(); }").Diagnostics,
            d => d.Id == DiagnosticIds.InaccessibleSymbol);
        Assert.Contains(Compile("namespace N; struct S { private int x; } int F(this S s) { return s.x; }")
            .Diagnostics, d => d.Id == DiagnosticIds.InaccessibleSymbol);
    }

    [Fact]
    public void ConstraintsConversionsAndExplicitTypeArgumentsParticipateInEachTier()
    {
        const string library = "namespace E; public int Pick(this int v) { return v; }";
        const string app = """
            using E;
            namespace N;
            public interface Size { int Get(); }
            struct S : Size { public int Get() { return 1; } }
            int Pick<T>(this T value) where T : Size { return value.Get(); }
            int SizeOf<T>(this T value) where T : Size { return value.Get(); }
            int Read(this Size value) { return value.Get(); }
            int Read(this char value) { return 1; }
            int Probe(this int* p) { return 1; }
            int Probe(this readonly int* p) { return 2; }
            int Exact(int* p) { return p.Probe(); }
            int Use(S x, int y) { return x.Pick() + y.Pick() + x.SizeOf<S>() + x.Read(); }
            """;
        var compilation = Compile(library, app);
        Valid(compilation);
        var exact = (BoundReturnStatement)compilation.SemanticModel.Functions.Single(f => f.Symbol.Name == "Exact").Body.Statements.Single();
        Assert.Equal("int*", Assert.IsType<BoundCallExpression>(exact.Expression).Function.Parameters[0].Type.ToDisplayString());
        Assert.True(Compile(library, app + "int Bad(int x) { return x.SizeOf<int>(); }").HasErrors);
    }

    [Fact]
    public void ShadowedOwnershipErrorAndAmbiguityAreFinal()
    {
        var own = Compile("""
            namespace N;
            struct S { public int F(unique<S> x) { return 1; } }
            int F(this S s, readonly unique<S>& x) { return 2; }
            int Run(S s, unique<S> v) { return s.F(v); }
            """);
        Assert.True(own.HasErrors);
        var ambiguous = Compile("namespace E; public int F(this int v, int* p) { return 0; }",
            "using E; namespace N; int F(this int v, int* p) { return v; } " +
            "int F(this int v, char* p) { return v; } int Run(int v) { return v.F(null); }");
        var error = Assert.Single(ambiguous.Diagnostics);
        Assert.Contains("N.F(", error.Message);
        Assert.Contains("int*", error.Message);
        Assert.Contains("char*", error.Message);
        Assert.DoesNotContain("E.F(", error.Message);
    }

    [Fact]
    public void MarkerPreservesFunctionPointerAbiAndInternalAccess()
    {
        Valid(Compile("namespace E; internal int Inc(this int x) { return x+1; }",
            "using E; namespace N; int Run(int x) { function int(int)* fp = &E.Inc; return fp(x) + x.Inc(); }"));
        Valid(Compile("namespace E; int Pick<T>(this T x) { return 1; } int Pick(this int x) { return 2; } " +
            "struct Box<T> { public T Item; } int Nested<T>(this Box<Box<T>>& b) { return 3; } " +
            "int Run(Box<Box<int>>& b) { return b.Nested() + 1.Pick() + 1.Pick<int>(); }"));
    }

    [Fact]
    public void OwnershipConversionsMatchDirectCalls()
    {
        Valid(Compile("namespace N; struct S {} void Observe(this weak<S> w) {} void Take(this unique<S> u) {} " +
            "void Use(shared<S> s) { Observe(s); s.Observe(); Take(new S()); (new S()).Take(); }"));
        foreach (string operand in new[] { "raw.Take()", "Take(raw)" })
            Assert.True(Compile($"namespace N; struct S {{}} void Take(this unique<S> u) {{}} void Use(S* raw) {{ {operand}; }}").HasErrors);
    }

    [Fact]
    public void LibrarySummaryTracksInvalidationThroughTheReceiver()
    {
        var lib = Compile("namespace E; public void End(this int* p) { delete(p); }");
        Valid(lib);
        var reference = XelibReader.Read(XelibWriter.Write(lib, new XelibWriteOptions("E")));
        foreach (string call in new[] { "p.End()", "End(p)" })
        {
            var app = Compilation.Create(new CompilationOptions(), [reference], SourceText.From(
                $"using E; namespace N; int Run() {{ int* p = new int(); {call}; return *p; }}"));
            Assert.Contains(app.Diagnostics, d => d.Id == DiagnosticIds.PointerUseAfterFree);
        }
    }

    [Fact]
    public void BorrowedResultCannotEscapeItsReceiver()
    {
        const string declarations = "namespace N; struct S { public int n; } int& Field(this S& s) { return s.n; } ";
        var direct = Compile(declarations + "int& Bad() { S s = S(); return Field(s); }");
        var dotted = Compile(declarations + "int& Bad() { S s = S(); return s.Field(); }");
        Assert.True(direct.HasErrors);
        Assert.Equal(direct.Diagnostics.Select(d => d.Id), dotted.Diagnostics.Select(d => d.Id));
    }

    [Fact]
    public void SourceFreeLibraryRetainsExtensionsAndOrdinaryStaticMethods()
    {
        var lib = Compile("""
            namespace E;
            public static struct Ops {
                public static T Identity<T>(T x) { return move x; }
            }
            public int Twice(this int n) { return n+n; }
            public T Echo<T>(this T x) { return move x; }
            public int Count<T>(this T[] items) { return items.Length; }
            public U Second<T,U>(this T x, U y) { return move y; }
            public int Through<T>(this T[] xs) { return xs.Count(); }
            """);
        Valid(lib);
        var reference = XelibReader.Read(XelibWriter.Write(lib, new XelibWriteOptions("E")));
        var c = Compilation.Create(new CompilationOptions(), [reference], SourceText.From("""
            using E;
            namespace App;
            int Run(int[] xs) { return xs.Count<int>().Twice().Echo() + xs.Through() + xs.Second(3).Echo<int>() + E.Echo<int>(4) + Ops.Identity(5); }
            """));
        Valid(c);
        _ = new LlvmIrGenerator().Generate(c);
    }

    [Theory]
    [InlineData("int", "v", "return x;")]
    [InlineData("int*", "v", "return *x;")]
    [InlineData("readonly int&", "v", "return x;")]
    [InlineData("shared<S>", "v", "return 1;")]
    [InlineData("weak<S>", "v", "return 1;")]
    [InlineData("unique<S>", "(move v)", "return 1;")]
    public void DirectAndExtensionProduceIdenticalMirAndLlvm(string type, string operand, string body)
    {
        Compilation Build(bool extension)
        {
            string marker = extension ? "this " : "";
            string call = extension ? operand + ".Read()" : "Read(" + operand + ")";
            return Compile($"namespace N; public struct S {{ }} int Read({marker}{type} x) {{ {body} }} " +
                $"public int Run({type} v) {{ return {call}; }}");
        }
        var direct = Build(false);
        var dotted = Build(true);
        Valid(direct);
        Valid(dotted);
        foreach (bool lowered in new[] {false, true})
            Assert.Equal(direct.GetMirFunctions(lowered).Select(f => MirPrinter.Dump(f)), dotted.GetMirFunctions(lowered).Select(f => MirPrinter.Dump(f)));
        Assert.Equal(Emit(direct), Emit(dotted));

        static (string Ir, string Assembly) Emit(Compilation compilation)
        {
            var target = LlvmTargetOptions.CreateHost();
            string assembly = "";
            var hooks = new LlvmOptimizationDiagnostics { Assembly = text => assembly = text };
            var options = new LlvmCodeGenerationOptions("N", optimizationDiagnostics: hooks);
            string ir = new LlvmIrGenerator().GenerateForTarget(compilation, target, "N", options);
            Assert.False(string.IsNullOrWhiteSpace(assembly));
            return (ir, assembly);
        }
    }

    [Theory]
    [InlineData("unique<S>", "void Sink(this unique<S> x) {}", "v.Sink();", "Sink(v);")]
    [InlineData("unique<S>", "void Sink(this unique<S> x) {}", "(move v).Sink(); (move v).Sink();", "Sink(move v); Sink(move v);")]
    [InlineData("S*", "void Sink(this S* x) { free(x); }", "v.Sink(); v->n = 2;", "Sink(v); v->n = 2;")]
    [InlineData("int&", "void Sink(this int& a, int& b) { a = b; }", "v.Sink(v);", "Sink(v, v);")]
    public void InvalidOwnershipAndBorrowDiagnosticsMatch(string type, string declaration, string dotted, string direct)
    {
        string Head(string body) => $"namespace N; struct S {{ public int n; }} {declaration} void Run({type} v) {{ {body} }}";
        var a = Compile(Head(direct));
        var b = Compile(Head(dotted));
        Assert.True(a.HasErrors);
        Assert.Equal(a.Diagnostics.Select(d => d.Id), b.Diagnostics.Select(d => d.Id));
    }

    [Theory]
    [InlineData("debug")]
    [InlineData("release")]
    public Task ReceiverRunsOnceBeforeArgumentsAndUnwinds(string profile) => ResumableRuntimeTests.Run("""
        namespace Example;
        static struct State { public static int Log; }
        struct Temp { public ~Temp() { State.Log = State.Log * 10 + 3; } }
        int Next(int digit) { State.Log = State.Log * 10 + digit; return digit; }
        int Fail() { Next(2); throw 7; }
        int Add(this int a, int b) { return a+b; }
        void Consume(this Temp v, int n) {}
        Temp Make() { Next(1); return Temp {}; }
        int Main() {
            if (Next(1).Add(Next(2)) != 3 || State.Log != 12) return 1;
            State.Log = 0;
            try { Make().Consume(Fail()); } catch (readonly int& error) { }
            if (State.Log != 123) return 2;
            return 42;
        }
        """, profile);
}
