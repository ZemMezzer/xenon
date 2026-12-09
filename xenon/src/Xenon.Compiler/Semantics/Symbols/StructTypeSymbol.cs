using System.Collections.Immutable;
using Xenon.Compiler.Semantics.Binding;
using Xenon.Compiler.Syntax;

namespace Xenon.Compiler.Semantics.Symbols;

public sealed class StructTypeSymbol : DeclaredTypeSymbol, IFieldStorageTypeSymbol
{
    private ImmutableArray<FieldSymbol> _fields = [];
    private ImmutableArray<FieldSymbol> _staticFields = [];
    private ImmutableArray<PropertySymbol> _properties = [];
    private ImmutableArray<IndexerSymbol> _indexers = [];
    private ImmutableArray<ConstantSymbol> _constants = [];
    private ImmutableArray<FunctionSymbol> _methods = [];
    private ImmutableArray<FunctionSymbol> _constructors = [];
    private ImmutableArray<FunctionSymbol> _virtualMethods = [];
    private ImmutableArray<GenericParameterSymbol> _typeParameters = [];

    internal StructTypeSymbol(
        string name,
        NamespaceSymbol containingNamespace,
        StructDeclarationSyntax declaration)
        : base(name, containingNamespace, "struct", origin: SymbolOrigin.Source(declaration),
            documentation: SymbolDocumentation.FromDeclaration(declaration),
            accessibility: AccessibilityFacts.FromSyntax(declaration.AccessModifierToken,
                declaration.SecondaryAccessModifierToken, Accessibility.Public))
    {
        Declaration = declaration;
        IsAllocator = declaration.IsAllocator;
        IsAbstract = declaration.IsAbstract;
        IsReadonly = declaration.IsReadonly;
        IsStatic = declaration.IsStatic;
        IsSealed = declaration.IsSealed || declaration.IsStatic;
        SetImplementation(new SourceSymbolImplementation(declaration));
    }

    internal StructTypeSymbol(string name, NamespaceSymbol containingNamespace, bool isAbstract,
        SymbolOrigin? origin = null, SymbolDocumentation? documentation = null,
        Accessibility accessibility = Accessibility.Public, bool isReadonly = false,
        bool isStatic = false, bool isSealed = false)
        : base(name, containingNamespace, "struct", origin: origin, documentation: documentation,
            accessibility: accessibility)
    {
        IsAbstract = isAbstract;
        IsReadonly = isReadonly;
        IsStatic = isStatic;
        IsSealed = isSealed || isStatic;
    }

    internal override string ToDisplayString(TypeDisplayFormat format, GenericParameterSymbol? templateReceiver)
    {
        if (templateReceiver is not null && GenericDefinition is { } definition)
        {
            string definitionName = format == TypeDisplayFormat.FullyQualified ? definition.FullName : definition.Name;
            return $"{definitionName}<{string.Join(", ", TypeArguments.Select(type => type.ToDisplayString(format, templateReceiver)))}>";
        }
        string name = base.ToDisplayString(format, templateReceiver);
        return TypeParameters.IsEmpty ? name : $"{name}<{string.Join(", ", TypeParameters.Select(parameter => parameter.Name))}>";
    }
    public override IEnumerable<Symbol> GetMembers() =>
        Fields.Cast<Symbol>().Concat(StaticFields).Concat(Properties).Concat(Indexers).Concat(Constants)
            .Concat(Methods.Where(method => method.ContainingSymbol == this)).Concat(Constructors)
            .Concat(new[] { InstanceInitializer, Destructor }.OfType<Symbol>());

    public override IEnumerable<Symbol> LookupMembers(string name)
    {
        return base.LookupMembers(name).Concat(BaseType?.LookupMembers(name) ?? []);
    }

    public ImmutableArray<FieldSymbol> Fields => _fields;

    public ImmutableArray<FieldSymbol> StaticFields => _staticFields;

    public ImmutableArray<PropertySymbol> Properties => _properties;
    public ImmutableArray<IndexerSymbol> Indexers => _indexers;
    public ImmutableArray<ConstantSymbol> Constants => _constants;

    public ImmutableArray<FieldSymbol> AllInstanceFields => BaseType is null ? _fields : BaseType.AllInstanceFields.AddRange(_fields);

    public ImmutableArray<FunctionSymbol> Methods => _methods;
    public ImmutableArray<FunctionSymbol> VirtualMethods => _virtualMethods;
    public ImmutableArray<GenericParameterSymbol> TypeParameters => _typeParameters;
    public override int GenericArity => GenericDefinition?.GenericArity ?? _typeParameters.Length;
    public bool IsGenericDefinition => !_typeParameters.IsEmpty;
    public StructTypeSymbol? GenericDefinition { get; private set; }
    public ImmutableArray<TypeSymbol> TypeArguments { get; private set; } = [];
    public bool IsGenericSpecialization => GenericDefinition is not null;
    public bool IsOpenGenericType => IsGenericDefinition ||
        IsGenericSpecialization && TypeArguments.Any(global::Xenon.Compiler.Semantics.GenericTypeFacts.ContainsGenericParameter);
    public bool IsConcreteType => !IsOpenGenericType;
    public override bool IsCompilerGenerated => IsGenericSpecialization;
    public override bool IsUserVisible => !IsGenericSpecialization;

    public FunctionSymbol? Constructor { get; private set; }
    public ImmutableArray<FunctionSymbol> Constructors => _constructors;

    public FunctionSymbol? InstanceInitializer { get; private set; }

    public FunctionSymbol? Destructor { get; private set; }

    private FunctionSymbol? _destructorGlue;

    /// <summary>The complete deterministic destructor operation for this concrete value type.</summary>
    public FunctionSymbol? CompleteDestructor
    {
        get
        {
            if (Destructor is not null) return Destructor;
            if (!TypeFacts.RequiresDestruction(this)) return null;
            return _destructorGlue ??= new FunctionSymbol(
                FunctionKind.DestructorGlue,
                this,
                [],
                Origin,
                Accessibility.Public);
        }
    }

    public StructTypeSymbol? BaseType { get; private set; }

    public ImmutableArray<InterfaceTypeSymbol> Interfaces { get; private set; } = [];

    public bool HasVirtualDispatch { get; private set; }

    // A descendant may introduce dispatch, but must never change its ancestors' ABI.
    public bool IntroducesVirtualDispatch => HasVirtualDispatch && BaseType?.HasVirtualDispatch != true;

    public StructTypeSymbol? DispatchStorageOwner => !HasVirtualDispatch ? null
        : IntroducesVirtualDispatch ? this : BaseType!.DispatchStorageOwner;

    // The complete base subobject (including tail padding) occupies element zero.
    public int DeclaredFieldStart => (BaseType is null ? 0 : 1) + (IntroducesVirtualDispatch ? 1 : 0);

    public bool IsAllocator { get; internal set; }
    public FunctionSymbol? AllocationOperator => Methods.FirstOrDefault(m => m.AllocationOperation == AllocationOperation.Allocate) ?? BaseType?.AllocationOperator;
    public FunctionSymbol? DeallocationOperator => Methods.FirstOrDefault(m => m.AllocationOperation == AllocationOperation.Deallocate) ?? BaseType?.DeallocationOperator;
    public ImmutableArray<FunctionSymbol> AllocationConstructors => [.. Methods.Where(m => m.AllocationOperation == AllocationOperation.Construct)];
    public bool RequiresAllocator => !AllocationConstructors.IsEmpty || BaseType?.RequiresAllocator == true;
    public bool IsAbstract { get; }
    public bool IsReadonly { get; }
    public bool IsStatic { get; }
    public bool IsSealed { get; }

    internal StructDeclarationSyntax Declaration { get; } = null!;

    internal void SetFields(ImmutableArray<FieldSymbol> fields)
    {
        if (!_fields.IsDefaultOrEmpty)
        {
            throw new InvalidOperationException($"fields for struct '{FullName}' are already defined");
        }

        _fields = fields;
    }

    internal void SetStaticFields(ImmutableArray<FieldSymbol> fields) => _staticFields = fields;

    internal void SetProperties(ImmutableArray<PropertySymbol> properties) => _properties = properties;
    internal void SetIndexers(ImmutableArray<IndexerSymbol> indexers) => _indexers = indexers;
    internal void SetConstants(ImmutableArray<ConstantSymbol> constants) => _constants = constants;

    internal void SetBaseType(StructTypeSymbol baseType) => BaseType = baseType;
    internal void ClearBaseType() => BaseType = null;

    internal void SetInterfaces(ImmutableArray<InterfaceTypeSymbol> interfaces) => Interfaces = interfaces;

    internal void SetHasVirtualDispatch() => HasVirtualDispatch = true;

    internal void SetVirtualMethods(ImmutableArray<FunctionSymbol> methods) => _virtualMethods = methods;
    internal void SetTypeParameters(ImmutableArray<GenericParameterSymbol> parameters)
    {
        _typeParameters = parameters;
        foreach (GenericParameterSymbol parameter in parameters) parameter.SetDeclaringSymbol(this);
    }
    internal void SetGenericSpecialization(StructTypeSymbol definition, ImmutableArray<TypeSymbol> typeArguments)
    {
        GenericDefinition = definition;
        TypeArguments = typeArguments;
    }

    internal void SetMethods(ImmutableArray<FunctionSymbol> methods)
    {
        if (!_methods.IsDefaultOrEmpty)
        {
            throw new InvalidOperationException($"methods for struct '{FullName}' are already defined");
        }

        _methods = methods;
    }

    internal void SetConstructor(FunctionSymbol constructor)
    {
        if (Constructor is not null)
        {
            throw new InvalidOperationException($"constructor for struct '{FullName}' is already defined");
        }

        Constructor = constructor;
    }

    internal void SetConstructors(ImmutableArray<FunctionSymbol> constructors)
    {
        _constructors = constructors;
        Constructor = constructors.FirstOrDefault();
        for (int index = 0; index < constructors.Length; index++)
            constructors[index].SetConstructorOverload(index, constructors.Length);
    }

    internal void SetInstanceInitializer(FunctionSymbol initializer) => InstanceInitializer = initializer;

    internal void SetDestructor(FunctionSymbol destructor)
    {
        if (Destructor is not null)
        {
            throw new InvalidOperationException($"destructor for struct '{FullName}' is already defined");
        }

        Destructor = destructor;
    }

    internal void SetDestructorGlue(FunctionSymbol destructor)
    {
        if (destructor.FunctionKind != FunctionKind.DestructorGlue ||
            !ReferenceEquals(destructor.ContainingStruct, this))
            throw new ArgumentException("The function is not destructor glue for this struct.", nameof(destructor));
        _destructorGlue = destructor;
    }

    public FieldSymbol? FindField(string name) =>
        _fields.FirstOrDefault(field => string.Equals(field.Name, name, StringComparison.Ordinal)) ??
        BaseType?.FindField(name);

    public IEnumerable<FunctionSymbol> FindMethods(string name)
    {
        var methods = new List<FunctionSymbol>();
        foreach (FunctionSymbol method in _methods.Where(method =>
                     string.Equals(method.Name, name, StringComparison.Ordinal))
                 .Concat(BaseType?.FindMethods(name) ?? []))
            if (!methods.Any(existing => existing.HasSameSignature(method))) methods.Add(method);
        return methods;
    }

    public FunctionSymbol? FindMethod(string name)
    {
        FunctionSymbol[] candidates = FindMethods(name).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    public PropertySymbol? FindProperty(string name) =>
        _properties.FirstOrDefault(property => string.Equals(property.Name, name, StringComparison.Ordinal)) ??
        BaseType?.FindProperty(name);

    public IEnumerable<IndexerSymbol> AllIndexers
    {
        get
        {
            var signatures = new HashSet<string>(StringComparer.Ordinal);
            return _indexers.Concat(BaseType?.AllIndexers ?? [])
                .Where(indexer => signatures.Add(TypeSignature.Indexer(indexer.Parameters, indexer.IsReadonly)));
        }
    }

    public ConstantSymbol? FindConstant(string name) =>
        _constants.FirstOrDefault(constant => string.Equals(constant.Name, name, StringComparison.Ordinal)) ??
        BaseType?.FindConstant(name);

    public FunctionSymbol? FindMethod(string name, bool isReadonly)
    {
        FunctionSymbol[] candidates = FindMethods(name).Where(method => method.IsReadonly == isReadonly).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    public FunctionSymbol? FindInstanceMethod(string name, bool receiverIsReadonly)
    {
        if (receiverIsReadonly)
        {
            return FindMethod(name, isReadonly: true) is { IsStatic: false } method
                ? method
                : null;
        }

        FunctionSymbol? mutable = FindMethod(name, isReadonly: false);
        if (mutable is { IsStatic: false })
            return mutable;

        return FindMethod(name, isReadonly: true) is { IsStatic: false } readOnly
            ? readOnly
            : null;
    }

    public FunctionSymbol? FindDestructor() => Destructor ?? BaseType?.FindDestructor();

    public bool Implements(InterfaceTypeSymbol target) =>
        Interfaces.Any(@interface => @interface.IsOrInherits(target)) ||
        (BaseType?.Implements(target) ?? false);

    public IEnumerable<InterfaceTypeSymbol> ImplementedInterfaces =>
        (BaseType?.ImplementedInterfaces ?? [])
        .Concat(Interfaces.SelectMany(@interface => @interface.SelfAndBaseInterfaces))
        .Distinct();

    public FunctionSymbol? FindInterfaceImplementation(FunctionSymbol required)
    {
        FunctionSymbol? declared = _methods.FirstOrDefault(candidate =>
            candidate.IsPublic &&
            !candidate.IsStatic &&
            (candidate.ContainingProperty is not null) == (required.ContainingInterfaceProperty is not null) &&
            (candidate.ContainingIndexer is not null) == (required.ContainingInterfaceIndexer is not null) &&
            candidate.Overrides(required));
        return declared ?? BaseType?.FindInterfaceImplementation(required);
    }
}

public enum ConstantEvaluationState
{
    Unresolved,
    Deferred,
    Evaluated,
}

public sealed class ConstantSymbol : Symbol
{
    internal ConstantSymbol(
        string name,
        TypeSymbol type,
        Symbol containingSymbol,
        ExpressionSyntax initializer,
        SyntaxNode declaration)
        : base(name, SymbolKind.Constant, containingSymbol)
    {
        Type = type;
        Initializer = initializer;
        Declaration = declaration;
        Accessibility = declaration is ModuleConstantDeclarationSyntax module
            ? AccessibilityFacts.FromSyntax(module.AccessModifierToken,
                module.SecondaryAccessModifierToken, Accessibility.Public)
            : declaration is TypeConstantDeclarationSyntax member
                ? AccessibilityFacts.FromSyntax(member.AccessModifierToken, member.SecondaryAccessModifierToken, Accessibility.Public)
                : Accessibility.Public;
        SetSourceOrigin(declaration);
    }

    internal ConstantSymbol(string name, TypeSymbol type, Symbol containingSymbol, object? value,
        bool hasValue, SymbolOrigin? origin = null, SymbolDocumentation? documentation = null,
        SymbolImplementation? implementation = null, Accessibility accessibility = Accessibility.Public)
        : base(name, SymbolKind.Constant, containingSymbol)
    {
        Type = type;
        Value = value;
        EvaluationState = hasValue ? ConstantEvaluationState.Evaluated : ConstantEvaluationState.Unresolved;
        Accessibility = accessibility;
        SetMetadata(origin ?? SymbolOrigin.CompilerGenerated, documentation);
        SetImplementation(implementation);
    }

    public TypeSymbol Type { get; }
    public Accessibility Accessibility { get; }
    public bool IsPublic => Accessibility == Accessibility.Public;
    public NamespaceSymbol ContainingNamespace => GetContainingSymbol<NamespaceSymbol>()!;
    public DeclaredTypeSymbol? ContainingType => GetContainingSymbol<DeclaredTypeSymbol>();
    public object? Value { get; private set; }
    public BoundExpression? BoundValue { get; private set; }
    public bool HasValue => EvaluationState == ConstantEvaluationState.Evaluated;
    public ConstantEvaluationState EvaluationState { get; private set; }
    public ConstantSymbol? GenericDefinition { get; private set; }
    internal ExpressionSyntax Initializer { get; } = null!;
    internal SyntaxNode Declaration { get; } = null!;
    internal SyntaxToken IdentifierToken => new SyntaxReference(Declaration).IdentifierToken;
    public override ImmutableArray<SyntaxReference> DeclaringSyntaxReferences =>
        Origin.Kind != SymbolOriginKind.Source ? base.DeclaringSyntaxReferences : [new(Declaration)];
    public override bool IsDefinition => true;

    internal void SetValue(object? value)
    {
        Value = value;
        EvaluationState = ConstantEvaluationState.Evaluated;
    }

    internal void SetBoundValue(BoundExpression value)
    {
        BoundValue = value;
        if (EvaluationState != ConstantEvaluationState.Evaluated)
            EvaluationState = ConstantEvaluationState.Deferred;
    }

    internal void SetGenericSpecialization(ConstantSymbol definition) => GenericDefinition = definition;
}

public sealed class IndexerSymbol : Symbol
{
    internal IndexerSymbol(
        DeclaredTypeSymbol containingType,
        TypeSymbol type,
        ImmutableArray<ParameterSymbol> parameters,
        Accessibility accessibility,
        IndexerDeclarationSyntax declaration)
        : base("this", SymbolKind.Property, containingType)
    {
        Type = type;
        Parameters = ParameterSymbol.Own(parameters, this);
        Accessibility = accessibility;
        Declaration = declaration;
        IsStatic = declaration.IsStatic;
        IsReadonly = declaration.IsReadonly || containingType is StructTypeSymbol { IsReadonly: true } && !declaration.IsStatic;
        IsVirtual = declaration.IsVirtual;
        IsOverride = declaration.IsOverride;
        IsAbstract = declaration.IsAbstract;
        SetSourceOrigin(declaration);
        ApplyParameterDocumentation();
    }

    internal IndexerSymbol(DeclaredTypeSymbol containingType, TypeSymbol type,
        ImmutableArray<ParameterSymbol> parameters, Accessibility accessibility,
        bool isStatic, bool isReadonly, bool isVirtual, bool isOverride, bool isAbstract,
        SymbolOrigin? origin = null, SymbolDocumentation? documentation = null,
        SymbolImplementation? implementation = null)
        : base("this", SymbolKind.Property, containingType)
    {
        Type = type;
        Parameters = ParameterSymbol.Own(parameters, this);
        Accessibility = accessibility;
        IsStatic = isStatic;
        IsReadonly = isReadonly;
        IsVirtual = isVirtual;
        IsOverride = isOverride;
        IsAbstract = isAbstract;
        SetMetadata(origin ?? SymbolOrigin.CompilerGenerated, documentation);
        SetImplementation(implementation);
    }

    public DeclaredTypeSymbol ContainingType => GetContainingSymbol<DeclaredTypeSymbol>()!;
    public TypeSymbol Type { get; }
    public ImmutableArray<ParameterSymbol> Parameters { get; }
    public Accessibility Accessibility { get; }
    public bool IsPublic => Accessibility == Accessibility.Public;
    public bool IsStatic { get; }
    public bool IsReadonly { get; }
    public bool IsVirtual { get; }
    public bool IsOverride { get; }
    public bool IsAbstract { get; }
    public FunctionSymbol? Getter { get; private set; }
    public FunctionSymbol? Setter { get; private set; }
    public IndexerSymbol? GenericDefinition { get; private set; }
    internal IndexerDeclarationSyntax Declaration { get; } = null!;
    public override ImmutableArray<SyntaxReference> DeclaringSyntaxReferences =>
        Origin.Kind != SymbolOriginKind.Source ? base.DeclaringSyntaxReferences : [new(Declaration)];
    public override bool IsDefinition => Getter?.IsDefinition == true || Setter?.IsDefinition == true;
    public override bool HasUserEditableIdentifier => false;

    internal void SetAccessors(FunctionSymbol? getter, FunctionSymbol? setter)
    {
        Getter = getter;
        Setter = setter;
    }

    internal void SetGenericSpecialization(IndexerSymbol definition) => GenericDefinition = definition;

    private void ApplyParameterDocumentation()
    {
        foreach (ParameterSymbol parameter in Parameters)
            if (Documentation.Parameters.TryGetValue(parameter.Name, out string? text))
                parameter.SetMetadata(parameter.Origin,
                    SymbolDocumentation.Empty with { Summary = text });
    }

    internal string GetAccessorName(bool getter) =>
        CreateAccessorName(getter ? "get_Item" : "set_Item", Parameters);

    internal static string CreateAccessorName(string prefix, ImmutableArray<ParameterSymbol> parameters)
    {
        string signature = parameters.IsEmpty
            ? "none"
            : string.Join("__", parameters.Select(parameter => EncodeTypeName(TypeSignature.Get(parameter.Type))));
        return $"{prefix}__{signature}";
    }

    private static string EncodeTypeName(string name) => string.Concat(name.Select(character =>
        char.IsAsciiLetterOrDigit(character) ? character.ToString() : $"_{(int)character:X2}"));
}

public sealed class PropertySymbol : Symbol
{
    internal PropertySymbol(
        string name,
        DeclaredTypeSymbol containingType,
        TypeSymbol type,
        Accessibility accessibility,
        PropertyDeclarationSyntax declaration)
        : base(name, SymbolKind.Property, containingType)
    {
        Type = type;
        Accessibility = accessibility;
        Declaration = declaration;
        IsStatic = declaration.IsStatic;
        IsReadonly = declaration.IsReadonly || containingType is StructTypeSymbol { IsReadonly: true } && !declaration.IsStatic;
        IsVirtual = declaration.IsVirtual;
        IsOverride = declaration.IsOverride;
        IsAbstract = declaration.IsAbstract;
        SetSourceOrigin(declaration);
    }

    internal PropertySymbol(string name, DeclaredTypeSymbol containingType, TypeSymbol type,
        Accessibility accessibility, bool isStatic, bool isReadonly, bool isVirtual,
        bool isOverride, bool isAbstract, SymbolOrigin? origin = null,
        SymbolDocumentation? documentation = null, SymbolImplementation? implementation = null)
        : base(name, SymbolKind.Property, containingType)
    {
        Type = type;
        Accessibility = accessibility;
        IsStatic = isStatic;
        IsReadonly = isReadonly;
        IsVirtual = isVirtual;
        IsOverride = isOverride;
        IsAbstract = isAbstract;
        SetMetadata(origin ?? SymbolOrigin.CompilerGenerated, documentation);
        SetImplementation(implementation);
    }

    public DeclaredTypeSymbol ContainingType => GetContainingSymbol<DeclaredTypeSymbol>()!;
    public TypeSymbol Type { get; }
    public Accessibility Accessibility { get; }
    public bool IsPublic => Accessibility == Accessibility.Public;
    public bool IsStatic { get; }
    public bool IsReadonly { get; }
    public bool IsVirtual { get; }
    public bool IsOverride { get; }
    public bool IsAbstract { get; }
    public FunctionSymbol? Getter { get; private set; }
    public FunctionSymbol? Setter { get; private set; }
    public PropertySymbol? GenericDefinition { get; private set; }
    internal PropertyDeclarationSyntax Declaration { get; } = null!;
    public override ImmutableArray<SyntaxReference> DeclaringSyntaxReferences =>
        Origin.Kind != SymbolOriginKind.Source ? base.DeclaringSyntaxReferences : [new(Declaration)];
    public override bool IsDefinition => Getter?.IsDefinition == true || Setter?.IsDefinition == true;

    internal void SetAccessors(FunctionSymbol? getter, FunctionSymbol? setter)
    {
        Getter = getter;
        Setter = setter;
    }

    internal void SetGenericSpecialization(PropertySymbol definition) => GenericDefinition = definition;
}

public sealed class FieldSymbol : Symbol
{
    public bool IsAllocatorField { get; init; }

    internal FieldSymbol(
        string name,
        DeclaredTypeSymbol containingType,
        TypeSymbol type,
        int ordinal,
        Accessibility accessibility,
        bool isStatic,
        bool isReadonly,
        object? constantValue,
        FieldDeclarationSyntax declaration)
        : base(name, SymbolKind.Field, containingType)
    {
        Type = type;
        Ordinal = ordinal;
        Accessibility = accessibility;
        IsStatic = isStatic;
        IsReadonly = isReadonly || !isStatic && containingType is StructTypeSymbol { IsReadonly: true } ||
            declaration.Type.GetQualifier(SyntaxKind.ReadonlyKeyword, TypeQualifierPosition.Postfix) is not null;
        ConstantValue = constantValue;
        Declaration = declaration;
        IsAllocatorField = declaration.AllocatorKeyword is not null;
        IsThreadLocal = declaration.IsThreadLocal;
        HasInitializer = declaration.Initializer is not null;
        SetSourceOrigin(declaration);
    }

    internal FieldSymbol(string name, DeclaredTypeSymbol containingType, TypeSymbol type, int ordinal,
        Accessibility accessibility, bool isStatic, bool isReadonly, bool isThreadLocal,
        bool hasInitializer, object? constantValue, SymbolOrigin? origin = null,
        SymbolDocumentation? documentation = null, SymbolImplementation? implementation = null)
        : base(name, SymbolKind.Field, containingType)
    {
        Type = type;
        Ordinal = ordinal;
        Accessibility = accessibility;
        IsStatic = isStatic;
        IsReadonly = isReadonly;
        IsThreadLocal = isThreadLocal;
        HasInitializer = hasInitializer;
        ConstantValue = constantValue;
        SetMetadata(origin ?? SymbolOrigin.CompilerGenerated, documentation);
        SetImplementation(implementation);
    }

    public DeclaredTypeSymbol ContainingType => GetContainingSymbol<DeclaredTypeSymbol>()!;

    public TypeSymbol Type { get; }

    // Instance-field index within ContainingType's own physical representation,
    // not an index into a descendant's flattened AllInstanceFields collection.
    public int Ordinal { get; }

    public Accessibility Accessibility { get; }

    public bool IsPublic => Accessibility == Accessibility.Public;

    public bool IsStatic { get; }

    public bool IsThreadLocal { get; }

    public bool HasInitializer { get; }

    public bool IsReadonly { get; }

    public object? ConstantValue { get; private set; }

    internal void SetConstantValue(object? value) => ConstantValue = value;

    public BoundExpression? Initializer { get; private set; }
    public FieldSymbol? GenericDefinition { get; private set; }

    internal FieldDeclarationSyntax Declaration { get; } = null!;
    public override ImmutableArray<SyntaxReference> DeclaringSyntaxReferences =>
        Origin.Kind != SymbolOriginKind.Source ? base.DeclaringSyntaxReferences : [new(Declaration)];
    public override bool IsDefinition => true;

    internal void SetInitializer(BoundExpression initializer) => Initializer = initializer;
    internal void SetGenericSpecialization(FieldSymbol definition) => GenericDefinition = definition;
}
