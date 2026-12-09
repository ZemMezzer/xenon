using System.Collections.Immutable;
using Xenon.Compiler.Semantics.Binding;
using Xenon.Compiler.Semantics.Symbols;

namespace Xenon.Compiler.Semantics;

public sealed record IntrinsicParameter(string TypeDisplay, string Name);
public sealed record IntrinsicSignature(string ReturnType, ImmutableArray<IntrinsicParameter> Parameters)
{
    internal RawAllocationKind? AllocationKind { get; init; }
}

/// <summary>Callable forms for a compiler intrinsic selected after ordinary callable lookup.</summary>
public sealed record IntrinsicCallInfo(string Name, TypeSymbol? OperandType)
{
    internal static TypeSymbol AllocationSizeType => BuiltinTypes.NUInt;
    private static readonly ImmutableArray<IntrinsicSignature> Malloc = [
        Allocation(RawAllocationKind.Malloc, "size"), Allocation(RawAllocationKind.AlignedMalloc, "size", "alignment")];
    private static readonly ImmutableArray<IntrinsicSignature> Calloc = [Allocation(RawAllocationKind.Calloc, "count", "size")];

    internal static ImmutableArray<IntrinsicSignature> RawAllocationForms(string name) => name switch
    {
        "malloc" => Malloc,
        "calloc" => Calloc,
        _ => [],
    };

    private static IntrinsicSignature Allocation(RawAllocationKind kind, params string[] names) =>
        new("void*", [.. names.Select(name => new IntrinsicParameter(AllocationSizeType.ToDisplayString(), name))]) { AllocationKind = kind };

    public ImmutableArray<IntrinsicSignature> GetSignatures() => Name switch
    {
        "free" or "delete" when OperandType is PointerTypeSymbol or ArrayTypeSymbol =>
            [Unary(OperandType.ToDisplayString(), "pointer")],
        "free" or "delete" => [Unary("T*", "pointer"), Unary("T[]", "pointer")],
        "destruct" => [Unary(OperandType is null or ErrorTypeSymbol ? "T" : OperandType.ToDisplayString(), "value")],
        _ => RawAllocationForms(Name),
    };

    private static IntrinsicSignature Unary(string type, string name) => new("void", [new(type, name)]);
}
