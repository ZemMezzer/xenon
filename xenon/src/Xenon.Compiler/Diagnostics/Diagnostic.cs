using System.Collections.Immutable;
using Xenon.Compiler.Text;

namespace Xenon.Compiler.Diagnostics;

public sealed record Diagnostic(
    DiagnosticSeverity Severity,
    string Message,
    TextLocation Location)
{
    public required string Id { get; init; }
    public ImmutableArray<RelatedDiagnosticLocation> RelatedLocations { get; init; } = [];

    // Parser recovery can request the same insertion more than once. Semantic MIR
    // diagnostics retain the violation identities assigned by their own analysis.
    internal static ImmutableArray<Diagnostic> CollectSyntaxDiagnostics(IEnumerable<Diagnostic> diagnostics) =>
        [.. diagnostics.Distinct(ExactComparer.Instance)];

    private sealed class ExactComparer : IEqualityComparer<Diagnostic>
    {
        internal static readonly ExactComparer Instance = new();
        public bool Equals(Diagnostic? left, Diagnostic? right) => ReferenceEquals(left, right) ||
            left is not null && right is not null && left.Severity == right.Severity && left.Id == right.Id &&
            left.Message == right.Message && left.Location == right.Location &&
            left.RelatedLocations.AsSpan().SequenceEqual(right.RelatedLocations.AsSpan());

        public int GetHashCode(Diagnostic diagnostic) =>
            HashCode.Combine(diagnostic.Id, diagnostic.Severity, diagnostic.Location, diagnostic.Message);
    }
}

public sealed record RelatedDiagnosticLocation(TextLocation Location, string? Message = null);
