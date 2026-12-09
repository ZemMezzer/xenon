using System.Diagnostics;
using System.Runtime.CompilerServices;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;
using Xenon.ProjectSystem;
using Xenon.ProjectSystem.LanguageServices;
using Xunit;
using Xunit.Abstractions;

namespace Xenon.Compiler.Tests.ProjectSystem;

public sealed class LanguageServicesPerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public async Task EditorWorkloadReportsColdAndRepeatedMeasurements()
    {
        using var directory = new WorkspaceTestDirectory();
        const string library = "namespace Lib; public struct Box { public int Value; }";
        directory.WriteProject("Lib", "static-library", sources: [("box.xe", library)]);
        string source = "using Lib; namespace App;\n" + string.Join('\n', Enumerable.Range(0, 64)
            .Select(i => $"int F{i}(Box box) {{ var copy = box.Value; return copy + {i}; }}"));
        var files = Enumerable.Range(0, 15).Select(i => ($"other{i}.xe", $"namespace App; int Other{i}() {{ return {i}; }}"))
            .Append(("active.xe", source)).ToArray();
        directory.WriteProject("App", "executable", ["../Lib/Lib.xeproj"], files);
        var text = SourceText.From(source);
        await Measure("lex", () => Task.FromResult(LexedSource.Lex(text)));
        await Measure("parse including lex", () => Task.FromResult(SyntaxTree.Parse(text)));
        using Workspace workspace = await MeasureOnce("load workspace", () => Task.FromResult(directory.CreateWorkspace()));
        var project = workspace.CurrentSnapshot.RootProject;
        var document = project.Documents.Single(d => Path.GetFileName(d.PhysicalPath) == "active.xe");
        var compilation = await MeasureOnce("bind both projects", () => project.GetCompilationAsync());
        Assert.Empty(compilation.Diagnostics);
        Assert.Same(compilation, await project.GetCompilationAsync());
        var service = new DocumentLanguageServices(workspace.CurrentSnapshot, document.Id);
        int field = source.LastIndexOf("Value", StringComparison.Ordinal);
        await Measure("classification", service.GetSemanticClassificationsAsync);
        await Measure("completion", () => service.GetCompletionsAsync(field));
        int returnOperand = source.LastIndexOf("copy +", StringComparison.Ordinal);
        await Measure("contextual keyword completion", () => service.GetCompletionsAsync(returnOperand));
        await Measure("hover", () => service.GetHoverAsync(field));
        await Measure("diagnostics", service.GetDiagnosticsAsync);
        Assert.Contains("int Value", (await service.GetHoverAsync(field))!.Display);
        Assert.Contains(await service.GetCompletionsAsync(field), c => c.Name == "Value");

        var changed = await MeasureOnce("edit active document", () => Task.FromResult(workspace.OpenDocument(document.Id,
            source.Replace("copy + 63", "copy - 63", StringComparison.Ordinal), new DocumentVersion(1))));
        Assert.Equal(1, changed.Metrics.DocumentsReparsed);
        await MeasureOnce("bind edited project", () => changed.RootProject.GetCompilationAsync());
        var oldTokens = await new DocumentLanguageServices(changed, document.Id).GetSemanticClassificationsAsync();
        var other = changed.Projects.Single(p => p.Id != project.Id).Documents.Single();
        var affected = await MeasureOnce("edit dependency", () => Task.FromResult(workspace.OpenDocument(other.Id,
            library.Replace("int Value", "long Value", StringComparison.Ordinal), new DocumentVersion(1))));
        Assert.Equal(2, affected.Metrics.ProjectsInvalidated);
        var errors = await MeasureOnce("dependent diagnostics", new DocumentLanguageServices(affected, document.Id).GetDiagnosticsAsync);
        Assert.NotEmpty(errors);
        var after = workspace.OpenDocument(other.Id,
            library.Replace("int Value;", "int Value { get { return 1; } }", StringComparison.Ordinal), new DocumentVersion(2));
        Assert.Same(changed.GetDocument(document.Id).SyntaxTree, after.GetDocument(document.Id).SyntaxTree);
        var newTokens = await new DocumentLanguageServices(after, document.Id).GetSemanticClassificationsAsync();
        Assert.Equal(ClassificationKind.Field, Assert.Single(oldTokens, token => token.Span.Start == field).Kind);
        Assert.Equal(ClassificationKind.Property, Assert.Single(newTokens, token => token.Span.Start == field).Kind);
    }

    private async Task<T> MeasureOnce<T>(string name, Func<Task<T>> operation)
    {
        long allocated = GC.GetTotalAllocatedBytes(true);
        long start = Stopwatch.GetTimestamp();
        T result = await operation();
        output.WriteLine($"{name}: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F3} ms, {GC.GetTotalAllocatedBytes(true) - allocated} bytes");
        return result;
    }

    private async Task Measure<T>(string name, Func<Task<T>> operation)
    {
        await MeasureOnce(name + " first", operation);
        const int samples = 7;
        var times = new double[samples];
        var allocations = new long[samples];
        for (int i = 0; i < samples; i++)
        {
            long bytes = GC.GetTotalAllocatedBytes(true);
            long start = Stopwatch.GetTimestamp();
            await operation();
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            allocations[i] = GC.GetTotalAllocatedBytes(true) - bytes;
        }
        Array.Sort(times);
        Array.Sort(allocations);
        output.WriteLine($"{name} warm median ({samples}): {times[samples / 2]:F3} ms, {allocations[samples / 2]} bytes");
    }

    [Fact]
    public async Task RetiredGenerationsAreCollectibleWhileWorkspaceIsStillOpen()
    {
        using var directory = new WorkspaceTestDirectory();
        directory.WriteProject("App");
        using var workspace = directory.CreateWorkspace();
        var id = workspace.CurrentSnapshot.Documents.Single().Id;
        for (int batch = 0; batch < 2; batch++)
        {
            var retired = await Task.Run(async () =>
            {
                var generations = new List<WeakReference>();
                for (int index = 0; index < 32; index++)
                    generations.AddRange(await ReplaceGeneration(workspace, id, batch * 32 + index + 1));
                return generations;
            });
            // A completing request can still have its frame on a worker's stack.
            // Yield the continuation before asking the GC about retired generations.
            for (int attempt = 0; attempt < 10 && retired.Any(weak => weak.IsAlive); attempt++)
            {
                await Task.Delay(20);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
            Assert.Empty(retired.Select((weak, i) => (weak, i)).Where(item => item.weak.IsAlive)
                .Select(item => $"generation {item.i / 3}, {item.weak.Target?.GetType().Name}"));
            output.WriteLine($"After {(batch + 1) * 32} edits: live managed heap {GC.GetTotalMemory(false)} bytes, {retired.Count} retired objects released");
        }
        Assert.Single(workspace.CurrentSnapshot.Documents);
        GC.KeepAlive(workspace);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference[]> ReplaceGeneration(Workspace workspace, DocumentId id, int version)
    {
        using var request = workspace.CreateAnalysisRequest();
        var old = request.Snapshot;
        var doc = old.GetDocument(id);
        var model = await old.RootProject.GetSemanticModelAsync(id);
        var service = new DocumentLanguageServices(old, id, request.CancellationToken);
        var reads = await Task.WhenAll(Task.Run(service.GetSemanticClassificationsAsync),
            Task.Run(service.GetSemanticClassificationsAsync));
        Assert.Equal(reads[0], reads[1]);
        Assert.NotSame(reads[0], reads[1]);
        workspace.OpenDocument(id, $"namespace App; int Value() {{ return {version}; }}", new DocumentVersion(version));
        Assert.True(request.CancellationToken.IsCancellationRequested);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(service.GetDiagnosticsAsync);
        return [new WeakReference(old), new WeakReference(doc.SyntaxTree), new WeakReference(model)];
    }
}
