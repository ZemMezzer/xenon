using Xenon.Compiler.Semantics.Symbols;

namespace Xenon.Compiler.Semantics.Binding;

public sealed record BoundFunction(
    FunctionSymbol Symbol,
    BoundBlockStatement Body)
{
    internal bool HasValidSignature => !TypeIdentity.AreSame(Symbol.ReturnType, BuiltinTypes.Error) &&
        Symbol.Parameters.All(parameter => !TypeIdentity.AreSame(parameter.Type, BuiltinTypes.Error) &&
            !TypeIdentity.AreSame(parameter.Type, BuiltinTypes.Void));
}
