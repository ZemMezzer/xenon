using System.Collections.Immutable;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;

namespace Xenon.Compiler.Semantics.Binding;

public sealed record BoundLiteralExpression(object? Value, TypeSymbol LiteralType) : BoundExpression(LiteralType)
{
    public override BoundKind Kind => BoundKind.LiteralExpression;
}

public sealed record BoundVariableExpression(VariableSymbol Variable) : BoundExpression(Variable.Type)
{
    public override BoundKind Kind => BoundKind.VariableExpression;
}

public sealed record BoundThisExpression(DeclaredTypeSymbol ContainingType, PointerTypeSymbol PointerType) : BoundExpression(PointerType)
{
    public override BoundKind Kind => BoundKind.ThisExpression;
}

public sealed record BoundUnaryExpression(
    SyntaxKind OperatorKind,
    BoundExpression Operand,
    TypeSymbol ResultType,
    bool IsPostfix = false) : BoundExpression(ResultType)
{
    public override BoundKind Kind => BoundKind.UnaryExpression;
}

public sealed record BoundMoveExpression(
    BoundExpression Source) : BoundExpression(Source.Type)
{
    // The semantic place is retained because a reference expression may have
    // been dereferenced in the bound tree.  Lowering uses this identity to
    // transfer the original place's destruction responsibility.
    public VariableSymbol? TrackedVariable { get; init; }
    public ImmutableArray<FieldSymbol> TrackedPath { get; init; } = [];
    public override BoundKind Kind => BoundKind.MoveExpression;
}

/// <summary>A semantic by-value copy. Fresh temporaries and explicit moves bypass this node.</summary>
public sealed record BoundCopyExpression(
    BoundExpression Source) : BoundExpression(Source.Type)
{
    public override BoundKind Kind => BoundKind.CopyExpression;
}

/// <summary>Compiler-generated finalization after a user destructor body: own fields, then base.</summary>
public sealed record BoundDestroyFieldsExpression(
    StructTypeSymbol StructType) : BoundExpression(BuiltinTypes.Void)
{
    public override BoundKind Kind => BoundKind.DestroyFieldsExpression;
}

/// <summary>Compiler-generated destruction of the ownership handle passed to an ownership helper.</summary>
public sealed record BoundOwnershipDestructionExpression(
    OwnershipTypeSymbol OwnershipType,
    FunctionSymbol? ElementDestructor) : BoundExpression(BuiltinTypes.Void)
{
    public override BoundKind Kind => BoundKind.OwnershipDestructionExpression;
}

public sealed record BoundStorageDestructionExpression(
    StorageTypeSymbol StorageType,
    FunctionSymbol? ElementDestructor) : BoundExpression(BuiltinTypes.Void)
{
    public override BoundKind Kind => BoundKind.StorageDestructionExpression;
}

/// <summary>A fresh heap result adopted directly into its first and only owner.</summary>
public sealed record BoundUniqueAdoptionExpression(
    BoundExpression Allocation,
    UniqueTypeSymbol UniqueType) : BoundExpression(UniqueType)
{
    public override BoundKind Kind => BoundKind.UniqueAdoptionExpression;
}

public sealed record BoundSharedAdoptionExpression(
    BoundExpression Allocation,
    SharedTypeSymbol SharedType) : BoundExpression(SharedType)
{
    public override BoundKind Kind => BoundKind.SharedAdoptionExpression;
}

public sealed record BoundWeakConversionExpression(
    BoundExpression Shared,
    WeakTypeSymbol WeakType) : BoundExpression(WeakType)
{
    public override BoundKind Kind => BoundKind.WeakConversionExpression;
}

public sealed record BoundLockExpression(
    BoundExpression Weak,
    SharedTypeSymbol SharedType) : BoundExpression(SharedType)
{
    public override BoundKind Kind => BoundKind.LockExpression;
}

/// <summary>A destructible prvalue whose lifetime ends with its enclosing full expression.</summary>
public sealed record BoundFullExpressionTemporary(
    BoundExpression Value,
    FunctionSymbol Destructor);

/// <summary>
/// One language full-expression and every unconsumed temporary constructed
/// while evaluating it, in construction order.
/// </summary>
public sealed record BoundFullExpression(
    BoundExpression Expression,
    ImmutableArray<BoundFullExpressionTemporary> Temporaries) : BoundExpression(Expression.Type)
{
    public override BoundKind Kind => BoundKind.FullExpression;
}

public sealed record BoundBinaryExpression(
    BoundExpression Left,
    SyntaxKind OperatorKind,
    BoundExpression Right,
    TypeSymbol ResultType) : BoundExpression(ResultType)
{
    public override BoundKind Kind => BoundKind.BinaryExpression;
}

/// <summary>The place captured by the nearest enclosing derived compound assignment.</summary>
public sealed record BoundCapturedPlaceExpression(TypeSymbol ValueType, bool OwnsValue = false) : BoundExpression(ValueType)
{
    public override BoundKind Kind => BoundKind.CapturedPlaceExpression;
}

public sealed record BoundAssignmentExpression(
    BoundExpression Target,
    SyntaxKind OperatorKind,
    BoundExpression Expression) : BoundExpression(
        Target.Type is AtomicTypeSymbol atomic ? atomic.ElementType : Target.Type)
{
    public override BoundKind Kind => BoundKind.AssignmentExpression;
    public bool CapturesTarget { get; init; }
    public bool IsInitialization { get; init; }
    public MovedPlaceReinitializationState MovedPlaceReinitialization { get; init; }
    public bool ReinitializesMovedPlace =>
        MovedPlaceReinitialization != MovedPlaceReinitializationState.Live;
    public FieldSymbol? ConstructorField { get; init; }
    public bool RequiresRuntimeInitializationCheck { get; init; }
    /// <summary>A low-level write through raw-pointer storage. The previous bytes are not destroyed.</summary>
    public bool IsRawPlacement { get; init; }
}

public enum MovedPlaceReinitializationState
{
    Live,
    DefinitelyMoved,
    MaybeMoved,
}

public sealed record BoundCompareExchangeExpression(
    BoundExpression Target,
    BoundExpression Expected,
    BoundExpression Desired) : BoundExpression(BuiltinTypes.Bool)
{
    public override BoundKind Kind => BoundKind.CompareExchangeExpression;
}

public sealed record BoundSwapExpression(
    BoundExpression Left,
    BoundExpression Right) : BoundExpression(BuiltinTypes.Void)
{
    public override BoundKind Kind => BoundKind.SwapExpression;
}

public sealed record BoundCompoundAccessorAssignmentExpression(
    BoundExpression Receiver,
    FunctionSymbol Getter,
    FunctionSymbol Setter,
    ImmutableArray<BoundExpression> Arguments,
    SyntaxKind OperatorKind,
    BoundExpression Value,
    bool IsPointerAccess,
    InterfaceTypeSymbol? InterfaceType) : BoundExpression(Getter.ReturnType)
{
    public override BoundKind Kind => BoundKind.CompoundAccessorAssignmentExpression;
    public bool UsesUserOperator { get; init; }
}

public sealed record BoundMethodCallExpression(
    BoundExpression Receiver,
    FunctionSymbol Method,
    ImmutableArray<BoundExpression> Arguments,
    bool IsPointerAccess) : BoundExpression(Method.ReturnType)
{
    public override BoundKind Kind => BoundKind.MethodCallExpression;
}

public sealed record BoundPropertySetExpression(
    BoundExpression Receiver,
    PropertySymbol Property,
    BoundExpression Value,
    bool IsPointerAccess) : BoundExpression(Property.Type)
{
    public override BoundKind Kind => BoundKind.PropertySetExpression;
}

public sealed record BoundInterfacePropertySetExpression(
    BoundExpression Receiver,
    InterfaceTypeSymbol InterfaceType,
    InterfacePropertySymbol Property,
    BoundExpression Value,
    bool IsPointerAccess) : BoundExpression(Property.Type)
{
    public override BoundKind Kind => BoundKind.InterfacePropertySetExpression;
}

public sealed record BoundIndexerSetExpression(
    BoundExpression Receiver,
    IndexerSymbol Indexer,
    ImmutableArray<BoundExpression> Arguments,
    BoundExpression Value) : BoundExpression(Indexer.Type)
{
    public override BoundKind Kind => BoundKind.IndexerSetExpression;
}

public sealed record BoundInterfaceIndexerSetExpression(
    BoundExpression Receiver,
    InterfaceTypeSymbol InterfaceType,
    InterfaceIndexerSymbol Indexer,
    ImmutableArray<BoundExpression> Arguments,
    BoundExpression Value) : BoundExpression(Indexer.Type)
{
    public override BoundKind Kind => BoundKind.InterfaceIndexerSetExpression;
}

public sealed record BoundMemberAccessExpression(
    BoundExpression Receiver,
    FieldSymbol Field,
    bool IsPointerAccess) : BoundExpression(Field.Type)
{
    public override BoundKind Kind => BoundKind.MemberAccessExpression;
}

public sealed record BoundStaticFieldExpression(FieldSymbol Field) : BoundExpression(Field.Type)
{
    public override BoundKind Kind => BoundKind.StaticFieldExpression;
}

public sealed record BoundTypeLayoutExpression(
    SyntaxKind OperatorKind,
    TypeSymbol TargetType,
    FieldSymbol? Field) : BoundExpression(BuiltinTypes.NUInt)
{
    public override BoundKind Kind => BoundKind.TypeLayoutExpression;
}

public sealed record BoundCastExpression(
    BoundExpression Expression,
    TypeSymbol TargetType) : BoundExpression(TargetType)
{
    public override BoundKind Kind => BoundKind.CastExpression;
}

public sealed record BoundInterfaceConversionExpression(
    BoundExpression Source,
    StructTypeSymbol SourceType,
    InterfaceTypeSymbol InterfaceType) : BoundExpression(InterfaceType)
{
    public override BoundKind Kind => BoundKind.InterfaceConversionExpression;
}

public sealed record BoundReferenceConversionExpression(
    BoundExpression Source,
    ReferenceTypeSymbol ReferenceType) : BoundExpression(ReferenceType)
{
    public override BoundKind Kind => BoundKind.ReferenceConversionExpression;
}

public sealed record BoundReferenceDereferenceExpression(
    BoundExpression Reference,
    ReferenceTypeSymbol ReferenceType) : BoundExpression(ReferenceType.ElementType)
{
    public override BoundKind Kind => BoundKind.ReferenceDereferenceExpression;
}

public sealed record BoundLifetimeValueExpression(
    BoundExpression Source,
    LifetimeModifierTypeSymbol ModifierType) : BoundExpression(ModifierType.ElementType)
{
    public override BoundKind Kind => BoundKind.LifetimeValueExpression;
}

public sealed record BoundDefaultValueExpression(TypeSymbol ValueType) : BoundExpression(ValueType)
{
    public override BoundKind Kind => BoundKind.DefaultValueExpression;
}

public sealed record BoundStorageConstructExpression(
    BoundExpression Storage,
    TypeSymbol ValueType,
    BoundExpression? Value,
    FunctionSymbol? Constructor,
    ImmutableArray<BoundExpression> Arguments,
    bool IsDefaultInitialization) : BoundExpression(BuiltinTypes.Void)
{
    public override BoundKind Kind => BoundKind.StorageConstructExpression;
}

public sealed record BoundExplicitDestructExpression(
    BoundExpression Target,
    TypeSymbol ValueType,
    FunctionSymbol? Destructor) : BoundExpression(BuiltinTypes.Void)
{
    public override BoundKind Kind => BoundKind.ExplicitDestructExpression;
    public VariableSymbol? TrackedVariable { get; init; }
    public ImmutableArray<FieldSymbol> TrackedPath { get; init; } = [];
}

public sealed record BoundStorageMoveExpression(
    BoundExpression Storage,
    StorageTypeSymbol StorageType) : BoundExpression(StorageType.ElementType)
{
    public override BoundKind Kind => BoundKind.StorageMoveExpression;
}

public sealed record BoundInterfaceMethodCallExpression(
    BoundExpression Receiver,
    InterfaceTypeSymbol InterfaceType,
    FunctionSymbol Method,
    ImmutableArray<BoundExpression> Arguments,
    bool IsPointerAccess) : BoundExpression(Method.ReturnType)
{
    public override BoundKind Kind => BoundKind.InterfaceMethodCallExpression;
}

public sealed record BoundIndexExpression(
    BoundExpression Receiver,
    BoundExpression Index,
    TypeSymbol ElementType) : BoundExpression(ElementType)
{
    public override BoundKind Kind => BoundKind.IndexExpression;
    public ImmutableArray<BoundExpression> Indices { get; init; } = [Index];
}

public sealed record BoundStructConstructionExpression(
    StructTypeSymbol StructType,
    ImmutableArray<BoundExpression> Arguments) : BoundExpression(StructType)
{
    public override BoundKind Kind => BoundKind.StructConstructionExpression;
    public bool IsDefaultInitialization { get; init; }
}

public sealed record BoundConstructorCallExpression(
    StructTypeSymbol StructType,
    FunctionSymbol Constructor,
    ImmutableArray<BoundExpression> Arguments) : BoundExpression(StructType)
{
    public override BoundKind Kind => BoundKind.ConstructorCallExpression;
}

public sealed record BoundBaseLifecycleCallExpression(
    FunctionSymbol Function,
    ImmutableArray<BoundExpression> Arguments) : BoundExpression(BuiltinTypes.Void)
{
    public override BoundKind Kind => BoundKind.BaseLifecycleCallExpression;
}

public sealed record BoundArrayCreationExpression(
    TypeSymbol ElementType,
    BoundExpression Length,
    ArrayTypeSymbol ArrayType,
    ArrayStorageKind Storage) : BoundExpression(ArrayType)
{
    public BoundExpression? Allocator { get; init; }
    public override BoundKind Kind => BoundKind.ArrayCreationExpression;
    public ImmutableArray<BoundExpression> Dimensions { get; init; } = [Length];
}

public sealed record BoundArrayMetadataExpression(
    BoundExpression Receiver,
    string Member,
    BoundExpression? Dimension = null) : BoundExpression(BuiltinTypes.Int)
{
    public override BoundKind Kind => BoundKind.ArrayMetadataExpression;
}

public sealed record BoundNewExpression(
    TypeSymbol AllocatedType,
    FunctionSymbol? Constructor,
    ImmutableArray<BoundExpression> Arguments,
    bool IsPositionalInitialization,
    PointerTypeSymbol PointerType) : BoundExpression(PointerType)
{
    public BoundExpression? Allocator { get; init; }
    public override BoundKind Kind => BoundKind.NewExpression;
    public StructTypeSymbol? StructType => AllocatedType as StructTypeSymbol;
    public bool IsDefaultInitialization { get; init; }
}

public sealed record BoundFreeExpression(BoundExpression Pointer) : BoundExpression(BuiltinTypes.Void)
{
    public override BoundKind Kind => BoundKind.FreeExpression;
}

public sealed record BoundDeleteExpression(
    BoundExpression Pointer,
    FunctionSymbol? Destructor) : BoundExpression(BuiltinTypes.Void)
{
    public override BoundKind Kind => BoundKind.DeleteExpression;
}

public enum RawAllocationKind
{
    Malloc,
    AlignedMalloc,
    Calloc,
}

public sealed record BoundRawAllocationExpression(
    RawAllocationKind AllocationKind,
    ImmutableArray<BoundExpression> Arguments,
    PointerTypeSymbol PointerType) : BoundExpression(PointerType)
{
    public override BoundKind Kind => BoundKind.RawAllocationExpression;
}

public sealed record BoundCallExpression(
    FunctionSymbol Function,
    ImmutableArray<BoundExpression> Arguments) : BoundExpression(Function.ReturnType)
{
    public bool IsExplicitConversion { get; init; }
    public override BoundKind Kind => BoundKind.CallExpression;
}

public sealed record BoundFunctionAddressExpression(
    FunctionSymbol Function,
    FunctionPointerTypeSymbol FunctionPointerType) : BoundExpression(FunctionPointerType)
{
    public override BoundKind Kind => BoundKind.FunctionAddressExpression;
}

public sealed record BoundFunctionValueCapture(
    CaptureVariableSymbol Variable,
    BoundExpression Initializer);

/// <summary>A first-class callable. Captures are stored in a shared, erased environment.</summary>
public sealed record BoundFunctionValueExpression(
    FunctionSymbol InvokeFunction,
    FunctionValueTypeSymbol FunctionValueType,
    ImmutableArray<BoundFunctionValueCapture> Captures) : BoundExpression(FunctionValueType)
{
    public override BoundKind Kind => BoundKind.FunctionValueExpression;
}

public sealed record BoundFunctionValueCallExpression(
    BoundExpression Target,
    FunctionValueTypeSymbol FunctionValueType,
    ImmutableArray<BoundExpression> Arguments) : BoundExpression(FunctionValueType.ReturnType)
{
    public override BoundKind Kind => BoundKind.FunctionValueCallExpression;
}

public sealed record BoundFunctionValueDestructionExpression(
    FunctionValueTypeSymbol FunctionValueType) : BoundExpression(BuiltinTypes.Void)
{
    public override BoundKind Kind => BoundKind.FunctionValueDestructionExpression;
}

public sealed record BoundIndirectCallExpression(
    BoundExpression Target,
    FunctionPointerTypeSymbol FunctionPointerType,
    ImmutableArray<BoundExpression> Arguments) : BoundExpression(FunctionPointerType.ReturnType)
{
    public override BoundKind Kind => BoundKind.IndirectCallExpression;
}

public sealed record BoundErrorExpression() : BoundExpression(BuiltinTypes.Error)
{
    public ImmutableArray<BoundExpression> RecoveryArguments { get; init; } = [];
    public override BoundKind Kind => BoundKind.ErrorExpression;
}

/// <summary>
/// A call argument lambda whose target type is intentionally deferred until
/// overload applicability has been evaluated for each candidate.
/// </summary>
internal sealed record BoundUnboundLambdaExpression(
    LambdaExpressionSyntax Syntax) : BoundExpression(BuiltinTypes.Error)
{
    public override BoundKind Kind => BoundKind.ErrorExpression;
}

/// <summary>
/// A function-name argument whose overload and representation are deferred until
/// the receiving callable or conversion parameter type is known.
/// </summary>
internal sealed record BoundUnboundFunctionExpression(
    ExpressionSyntax Syntax) : BoundExpression(BuiltinTypes.Error)
{
    public bool IsAddress => Syntax is UnaryExpressionSyntax { OperatorToken.Kind: SyntaxKind.AmpersandToken };
    public ExpressionSyntax NameSyntax => Syntax is UnaryExpressionSyntax address ? address.Operand : Syntax;
    public override BoundKind Kind => BoundKind.ErrorExpression;
}

// A nominal enum value whose numeric value must be recomputed once a target is selected.
// This node is never passed to LLVM emission.
public sealed record BoundDeferredConstantExpression(TypeSymbol ConstantType) : BoundExpression(ConstantType)
{
    public override BoundKind Kind => BoundKind.DeferredConstantExpression;
}

/// <summary>A validated open-generic method operation that is resolved after type substitution.</summary>
public sealed record BoundDeferredGenericMethodCallExpression(
    BoundExpression Receiver,
    Symbol Requirement,
    ImmutableArray<BoundExpression> Arguments,
    bool IsPointerAccess,
    TypeSymbol ResultType) : BoundExpression(ResultType)
{
    public override BoundKind Kind => BoundKind.DeferredGenericMethodCallExpression;
}

public enum BoundDeferredGenericOperationKind : ushort
{
    FunctionCall = 1,
    FieldGet = 2,
    FieldSet = 3,
    PropertyGet = 4,
    PropertySet = 5,
    IndexerGet = 6,
    IndexerSet = 7,
    Construction = 8,
    Allocation = 9,
    OperatorCall = 10,
}

/// <summary>
/// A source-independent structural operation whose concrete member can only be
/// selected after an open generic definition is specialized by its consumer.
/// </summary>
public sealed record BoundDeferredGenericOperationExpression(
    BoundDeferredGenericOperationKind Operation,
    BoundExpression? Receiver,
    Symbol Requirement,
    ImmutableArray<BoundExpression> Arguments,
    BoundExpression? Value,
    SyntaxKind OperatorKind,
    bool IsPointerAccess,
    TypeSymbol ResultType,
    ImmutableArray<TypeSymbol> TypeArguments = default) : BoundExpression(ResultType)
{
    public override BoundKind Kind => BoundKind.DeferredGenericOperationExpression;
}

/// <summary>A suspension point. The operand is evaluated once; Operation is retried on resume.</summary>
public sealed record BoundAwaitExpression(
    BoundExpression Operand,
    BoundExpression Operation,
    LocalVariableSymbol? ResultStorage,
    LocalVariableSymbol Continuation,
    TypeSymbol ResultType) : BoundExpression(ResultType)
{
    public override BoundKind Kind => BoundKind.AwaitExpression;
}

/// <summary>Transfers a prepared base subobject to complete-object cleanup after default initialization.</summary>
public sealed record BoundCompleteBaseInitializationExpression(StructTypeSymbol BaseType) : BoundExpression(BuiltinTypes.Void)
{
    public override BoundKind Kind => BoundKind.CompleteBaseInitializationExpression;
}
