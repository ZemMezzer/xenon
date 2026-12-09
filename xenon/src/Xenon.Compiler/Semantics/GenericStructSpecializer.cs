using System.Collections.Immutable;
using Xenon.Compiler.Diagnostics;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;

namespace Xenon.Compiler.Semantics;

internal enum GenericStructSpecializationState
{
    Created,
    ResolvingFields,
    FieldsResolved,
    ResolvingMembers,
    MembersResolved,
    ValidatingConstraints,
    ConstraintsValidated,
}

internal readonly record struct SpecializedStructFunction(
    FunctionSymbol Definition,
    StructTypeSymbol Owner,
    FunctionSymbol Specialized);

internal sealed class GenericStructSpecializer
{
    private readonly TypeFactory _types;
    private readonly DiagnosticBag _diagnostics;
    private readonly Action<StructTypeSymbol>? _constantsCompletedCallback;
    private readonly Func<NamespaceSymbol, NamespaceSymbol> _resolveNamespace;
    private readonly GenericConstraintValidator _constraintValidator = new();
    private readonly Dictionary<GenericInstantiationKey, StructTypeSymbol> _cache = [];
    private readonly Dictionary<GenericInstantiationKey, InterfaceTypeSymbol> _interfaceCache = [];
    private readonly Dictionary<StructTypeSymbol, ImmutableDictionary<GenericParameterSymbol, TypeSymbol>> _substitutions = [];
    private readonly Dictionary<InterfaceTypeSymbol, ImmutableDictionary<GenericParameterSymbol, TypeSymbol>> _interfaceSubstitutions = [];
    private readonly Dictionary<(FunctionSymbol Definition, StructTypeSymbol Owner), FunctionSymbol> _specializedFunctions = [];
    private readonly Dictionary<StructTypeSymbol, GenericStructSpecializationState> _states = [];
    private readonly Dictionary<StructTypeSymbol, TextLocation> _originLocations = [];
    private readonly Dictionary<InterfaceTypeSymbol, TextLocation> _interfaceOriginLocations = [];
    private readonly HashSet<StructTypeSymbol> _constantsCompleted = [];
    private readonly HashSet<StructTypeSymbol> _invalidConstraintSpecializations = [];
    private readonly HashSet<InterfaceTypeSymbol> _completedInterfaces = [];
    private readonly HashSet<InterfaceTypeSymbol> _resolvingInterfaces = [];
    private readonly bool _publishSpecializations;
    private bool _fieldsReady;
    private bool _membersReady;
    private bool _constantsReady;
    private bool _interfacesReady;

    public GenericStructSpecializer(TypeFactory types, DiagnosticBag diagnostics,
        Action<StructTypeSymbol>? constantsCompletedCallback = null,
        Func<NamespaceSymbol, NamespaceSymbol>? resolveNamespace = null,
        bool publishSpecializations = true)
    {
        _types = types;
        _diagnostics = diagnostics;
        _constantsCompletedCallback = constantsCompletedCallback;
        _resolveNamespace = resolveNamespace ?? (value => value);
        _publishSpecializations = publishSpecializations;
    }

    public IEnumerable<StructTypeSymbol> Specializations => _cache.Values;
    public bool OwnsSpecialization(StructTypeSymbol type) => _states.ContainsKey(type);
    public IEnumerable<InterfaceTypeSymbol> InterfaceSpecializations => _interfaceCache.Values;
    internal TypeFactory Types => _types;
    public int SpecializationCount => _cache.Count;
    public IEnumerable<SpecializedStructFunction> SpecializedFunctions => _specializedFunctions.Select(entry =>
        new SpecializedStructFunction(entry.Key.Definition, entry.Key.Owner, entry.Value));

    internal GenericStructSpecializer CreateSpeculative(DiagnosticBag diagnostics)
    {
        var result = new GenericStructSpecializer(
            _types, diagnostics, resolveNamespace: _resolveNamespace, publishSpecializations: false)
        {
            _fieldsReady = _fieldsReady,
            _membersReady = _membersReady,
            _constantsReady = _constantsReady,
        };
        foreach (var entry in _cache) result._cache.Add(entry.Key, entry.Value);
        foreach (var entry in _interfaceCache) result._interfaceCache.Add(entry.Key, entry.Value);
        foreach (var entry in _substitutions) result._substitutions.Add(entry.Key, entry.Value);
        foreach (var entry in _interfaceSubstitutions)
            result._interfaceSubstitutions.Add(entry.Key, entry.Value);
        foreach (var entry in _specializedFunctions) result._specializedFunctions.Add(entry.Key, entry.Value);
        foreach (var entry in _states) result._states.Add(entry.Key, entry.Value);
        foreach (var entry in _originLocations) result._originLocations.Add(entry.Key, entry.Value);
        foreach (var entry in _interfaceOriginLocations)
            result._interfaceOriginLocations.Add(entry.Key, entry.Value);
        result._constantsCompleted.UnionWith(_constantsCompleted);
        result._invalidConstraintSpecializations.UnionWith(_invalidConstraintSpecializations);
        result._completedInterfaces.UnionWith(_completedInterfaces);
        result._interfacesReady = _interfacesReady;
        return result;
    }

    internal void MergeFrom(GenericStructSpecializer speculative)
    {
        GenericInstantiationKey[] newKeys = speculative._cache.Keys
            .Where(key => !_cache.ContainsKey(key)).ToArray();
        foreach (GenericInstantiationKey key in newKeys)
        {
            StructTypeSymbol specialization = speculative._cache[key];
            _cache.Add(key, specialization);
            _substitutions.Add(specialization, speculative._substitutions[specialization]);
            _states.Add(specialization, speculative._states[specialization]);
            _originLocations.Add(specialization, speculative._originLocations[specialization]);
            if (speculative._constantsCompleted.Contains(specialization))
            {
                _constantsCompleted.Add(specialization);
                _constantsCompletedCallback?.Invoke(specialization);
            }
            if (speculative._invalidConstraintSpecializations.Contains(specialization))
                _invalidConstraintSpecializations.Add(specialization);
            if (specialization.IsConcreteType &&
                !speculative._invalidConstraintSpecializations.Contains(specialization))
                specialization.ContainingNamespace.TryDeclareType(specialization);
        }
        foreach (var entry in speculative._specializedFunctions.Where(entry =>
                     newKeys.Any(key => ReferenceEquals(speculative._cache[key], entry.Key.Owner))))
            _specializedFunctions.TryAdd(entry.Key, entry.Value);

        GenericInstantiationKey[] newInterfaceKeys = speculative._interfaceCache.Keys
            .Where(key => !_interfaceCache.ContainsKey(key)).ToArray();
        foreach (GenericInstantiationKey key in newInterfaceKeys)
        {
            InterfaceTypeSymbol specialization = speculative._interfaceCache[key];
            _interfaceCache.Add(key, specialization);
            _interfaceSubstitutions.Add(specialization,
                speculative._interfaceSubstitutions[specialization]);
            _interfaceOriginLocations.Add(specialization,
                speculative._interfaceOriginLocations[specialization]);
            if (speculative._completedInterfaces.Contains(specialization))
                _completedInterfaces.Add(specialization);
            if (specialization.IsConcreteType)
                specialization.ContainingNamespace.TryDeclareType(specialization);
        }
    }

    internal FunctionSymbol GetFunctionDefinition(FunctionSymbol function)
    {
        if (_specializedFunctions.FirstOrDefault(entry => ReferenceEquals(entry.Value, function)).Key.Definition is { } definition)
            return definition;
        if (function.ContainingStruct is { Origin.Kind: SymbolOriginKind.Library, GenericDefinition: { } genericDefinition } owner)
            return genericDefinition.Methods.Concat(genericDefinition.Constructors).FirstOrDefault(candidate =>
                ReferenceEquals(FindSpecializedFunction(candidate, owner), function)) ?? function;
        return function;
    }

    internal FunctionSymbol? FindSpecializedFunction(FunctionSymbol definition, StructTypeSymbol owner)
    {
        if (_specializedFunctions.TryGetValue((definition, owner), out FunctionSymbol? function)) return function;
        // Complete closed types loaded from XELIB are reused without respecializing their bodies.
        // Match their substituted callable signature, never their position among accessors/methods.
        if (owner.Origin.Kind != SymbolOriginKind.Library || owner.GenericDefinition is not { } genericDefinition ||
            !ReferenceEquals(definition.ContainingStruct, genericDefinition)) return null;
        var substitutions = genericDefinition.TypeParameters.Zip(owner.TypeArguments)
            .ToDictionary(pair => pair.First, pair => pair.Second);
        TypeSymbol result = Substitute(definition.ReturnType, substitutions);
        TypeSymbol[] parameters = definition.Parameters.Select(parameter => Substitute(parameter.Type, substitutions)).ToArray();
        IEnumerable<FunctionSymbol> candidates = owner.Methods
            .Concat(owner.Properties.SelectMany(property => new[] { property.Getter, property.Setter }.OfType<FunctionSymbol>()))
            .Concat(owner.Indexers.SelectMany(indexer => new[] { indexer.Getter, indexer.Setter }.OfType<FunctionSymbol>()))
            .Concat(owner.Constructors)
            .Concat(new[] { owner.Destructor, owner.InstanceInitializer }.OfType<FunctionSymbol>());
        return candidates.Distinct().SingleOrDefault(candidate =>
            candidate.FunctionKind == definition.FunctionKind && candidate.OperatorKind == definition.OperatorKind &&
            candidate.AccessorKind == definition.AccessorKind && candidate.IsStatic == definition.IsStatic &&
            candidate.IsReadonly == definition.IsReadonly && candidate.TypeParameters.Length == definition.TypeParameters.Length &&
            (candidate.Name == definition.Name || definition.FunctionKind == FunctionKind.Constructor) &&
            TypeIdentity.AreSame(candidate.ReturnType, result) && candidate.Parameters.Length == parameters.Length &&
            candidate.Parameters.Zip(parameters).All(pair => TypeIdentity.AreSame(pair.First.Type, pair.Second)));
    }

    public void CompleteFields()
    {
        _fieldsReady = true;
        CompleteAll(EnsureFields);
    }

    public void CompleteMembers()
    {
        CompleteFields();
        _membersReady = true;
        CompleteAll(EnsureMembers);
        foreach (StructTypeSymbol specialization in _cache.Values.ToArray())
            EnsureConstraintsValidated(specialization);
    }

    public void CompleteConstants()
    {
        _constantsReady = true;
        CompleteAll(EnsureConstants);
    }

    public void CompleteInterfaces()
    {
        _interfacesReady = true;
        while (true)
        {
            InterfaceTypeSymbol[] snapshot = _interfaceCache.Values.ToArray();
            foreach (InterfaceTypeSymbol specialization in snapshot)
                EnsureInterface(specialization);
            if (snapshot.Length == _interfaceCache.Count) return;
        }
    }

    public StructTypeSymbol? GetOrCreate(StructTypeSymbol definition,
        ImmutableArray<TypeSymbol> typeArguments, TextLocation location)
    {
        if (!definition.IsGenericDefinition)
        {
            _diagnostics.Report(location,
                $"generic type arguments cannot be applied because struct '{definition.Name}' is not generic",
                DiagnosticIds.GenericTypeArgumentsNotSupported);
            return null;
        }
        if (typeArguments.Length != definition.TypeParameters.Length)
        {
            _diagnostics.Report(location,
                $"generic struct '{definition.Name}' expects {definition.TypeParameters.Length} type argument(s), but {typeArguments.Length} were provided",
                DiagnosticIds.GenericArityMismatch);
            return null;
        }
        typeArguments = typeArguments.Select(_types.Intern).ToImmutableArray();
        var key = new GenericInstantiationKey(definition, typeArguments);
        if (_cache.TryGetValue(key, out StructTypeSymbol? existing))
        {
            EnsureAvailable(existing);
            return existing;
        }

        // A source-free library can already own the complete closed specialization.
        // Reuse its nominal identity for signatures, bodies and consumer expressions.
        StructTypeSymbol? imported = definition.ContainingNamespace.Structs.FirstOrDefault(type =>
            type.Origin.Kind == SymbolOriginKind.Library && !type.IsOpenGenericType &&
            ReferenceEquals(type.GenericDefinition, definition) &&
            type.TypeArguments.Length == typeArguments.Length &&
            type.TypeArguments.Zip(typeArguments).All(pair => TypeIdentity.AreSame(pair.First, pair.Second)));
        if (imported is not null) return imported;

        string name = $"{definition.Name}<{string.Join(",", typeArguments.Select(type => type.ToDisplayString(TypeDisplayFormat.FullyQualified)))}>";
        var specialized = new StructTypeSymbol(name, _resolveNamespace(definition.ContainingNamespace), definition.IsAbstract,
            SymbolOrigin.CompilerGenerated, definition.Documentation, definition.Accessibility,
            definition.IsReadonly, definition.IsStatic, definition.IsSealed) { IsAllocator = definition.IsAllocator };
        specialized.SetGenericSpecialization(definition, typeArguments);
        // Publish the skeleton before resolving fields so recursive constructed
        // types can find this in-progress specialization.
        _cache.Add(key, specialized);
        _states.Add(specialized, GenericStructSpecializationState.Created);
        _originLocations.Add(specialized, location);
        ImmutableDictionary<GenericParameterSymbol, TypeSymbol> substitutions = definition.TypeParameters
            .Zip(typeArguments).ToImmutableDictionary(pair => pair.First, pair => pair.Second);
        _substitutions.Add(specialized, substitutions);
        EnsureAvailable(specialized);
        return specialized;
    }

    public InterfaceTypeSymbol? GetOrCreate(InterfaceTypeSymbol definition,
        ImmutableArray<TypeSymbol> typeArguments, TextLocation location)
    {
        if (!definition.IsGenericDefinition)
        {
            _diagnostics.Report(location,
                $"generic type arguments cannot be applied because interface '{definition.Name}' is not generic",
                DiagnosticIds.GenericTypeArgumentsNotSupported);
            return null;
        }
        if (typeArguments.Length != definition.TypeParameters.Length)
        {
            _diagnostics.Report(location,
                $"generic interface '{definition.Name}' expects {definition.TypeParameters.Length} type argument(s), but {typeArguments.Length} were provided",
                DiagnosticIds.GenericArityMismatch);
            return null;
        }

        typeArguments = typeArguments.Select(_types.Intern).ToImmutableArray();
        var key = new GenericInstantiationKey(definition, typeArguments);
        if (_interfaceCache.TryGetValue(key, out InterfaceTypeSymbol? existing))
        {
            EnsureInterface(existing);
            return existing;
        }

        InterfaceTypeSymbol? imported = definition.ContainingNamespace.Interfaces.FirstOrDefault(type =>
            type.Origin.Kind == SymbolOriginKind.Library && !type.IsOpenGenericType &&
            ReferenceEquals(type.GenericDefinition, definition) &&
            type.TypeArguments.Length == typeArguments.Length &&
            type.TypeArguments.Zip(typeArguments).All(pair => TypeIdentity.AreSame(pair.First, pair.Second)));
        if (imported is not null) return imported;

        string name = $"{definition.Name}<{string.Join(",", typeArguments.Select(type =>
            type.ToDisplayString(TypeDisplayFormat.FullyQualified)))}>";
        var specialized = new InterfaceTypeSymbol(name, _resolveNamespace(definition.ContainingNamespace),
            SymbolOrigin.CompilerGenerated, definition.Documentation, definition.Accessibility);
        specialized.SetGenericSpecialization(definition, typeArguments);
        _interfaceCache.Add(key, specialized);
        _interfaceOriginLocations.Add(specialized, location);
        _interfaceSubstitutions.Add(specialized, definition.TypeParameters.Zip(typeArguments)
            .ToImmutableDictionary(pair => pair.First, pair => pair.Second));
        EnsureInterface(specialized);
        return specialized;
    }

    public IReadOnlyDictionary<GenericParameterSymbol, TypeSymbol> GetSubstitutions(StructTypeSymbol specialization) =>
        _substitutions[specialization];

    public GenericStructSpecializationState GetState(StructTypeSymbol specialization) => _states[specialization];

    public bool AreConstraintsSatisfied(StructTypeSymbol specialization)
    {
        if (!_states.ContainsKey(specialization))
            return true;
        EnsureConstraintsValidated(specialization);
        return !_invalidConstraintSpecializations.Contains(specialization);
    }

    public TextLocation GetOriginLocation(StructTypeSymbol specialization) =>
        _originLocations.GetValueOrDefault(specialization, TextLocation.None);

    public bool CompletePendingConstraints()
    {
        bool changed = false;
        foreach (StructTypeSymbol specialization in _cache.Values.ToArray())
        {
            GenericStructSpecializationState before = _states[specialization];
            EnsureConstraintsValidated(specialization);
            changed |= _states[specialization] != before;
        }
        return changed;
    }

    public void ReportUnresolvedConstraints()
    {
        foreach (StructTypeSymbol specialization in _cache.Values.Where(type =>
            _states[type] == GenericStructSpecializationState.MembersResolved).ToArray())
        {
            _diagnostics.Report(_originLocations[specialization],
                $"constraint validation for generic struct '{specialization.Name}' could not complete because a dependent specialization remained incomplete",
                DiagnosticIds.GenericSpecializationNotImplemented);
            _states[specialization] = GenericStructSpecializationState.ConstraintsValidated;
        }
    }

    private void CompleteAll(Action<StructTypeSymbol> complete)
    {
        while (true)
        {
            StructTypeSymbol[] snapshot = _cache.Values.ToArray();
            foreach (StructTypeSymbol specialization in snapshot)
                complete(specialization);
            if (snapshot.Length == _cache.Count) return;
        }
    }

    private void EnsureAvailable(StructTypeSymbol specialization)
    {
        if (_fieldsReady)
            EnsureFields(specialization);
        if (_constantsReady && _states[specialization] >= GenericStructSpecializationState.FieldsResolved)
            EnsureConstants(specialization);
        if (!_membersReady || _states[specialization] < GenericStructSpecializationState.FieldsResolved)
            return;
        EnsureMembers(specialization);
        if (_states[specialization] < GenericStructSpecializationState.MembersResolved)
            return;
        EnsureConstraintsValidated(specialization);
    }

    private void EnsureInterface(InterfaceTypeSymbol specialized)
    {
        if (!_interfacesReady || _completedInterfaces.Contains(specialized) ||
            !_resolvingInterfaces.Add(specialized))
            return;

        try
        {
            InterfaceTypeSymbol definition = specialized.GenericDefinition!;
            IReadOnlyDictionary<GenericParameterSymbol, TypeSymbol> substitutions =
                _interfaceSubstitutions[specialized];
            TextLocation origin = _interfaceOriginLocations[specialized];

            specialized.SetBaseInterfaces(definition.BaseInterfaces.Select(baseType =>
                Substitute(baseType, substitutions, origin)).OfType<InterfaceTypeSymbol>().ToImmutableArray());

            var methods = ImmutableArray.CreateBuilder<FunctionSymbol>();
            foreach (FunctionSymbol source in definition.Methods)
                methods.Add(SpecializeInterfaceFunction(source, specialized, substitutions, origin));
            specialized.SetMethods(methods.ToImmutable());

            var properties = ImmutableArray.CreateBuilder<InterfacePropertySymbol>();
            foreach (InterfacePropertySymbol source in definition.Properties)
            {
                TypeSymbol propertyType = Substitute(source.Type, substitutions, origin);
                var property = new InterfacePropertySymbol(source.Name, specialized, propertyType,
                    source.IsReadonly, SymbolOrigin.CompilerGenerated, source.Documentation);
                property.SetGenericSpecialization(source);
                FunctionSymbol? getter = source.Getter is null ? null :
                    SpecializeInterfaceFunction(source.Getter, property, substitutions, origin);
                FunctionSymbol? setter = source.Setter is null ? null :
                    SpecializeInterfaceFunction(source.Setter, property, substitutions, origin);
                property.SetAccessors(getter, setter);
                properties.Add(property);
            }
            specialized.SetProperties(properties.ToImmutable());

            var indexers = ImmutableArray.CreateBuilder<InterfaceIndexerSymbol>();
            foreach (InterfaceIndexerSymbol source in definition.Indexers)
            {
                TypeSymbol indexerType = Substitute(source.Type, substitutions, origin);
                ImmutableArray<ParameterSymbol> parameters =
                    SubstituteParameters(source.Parameters, substitutions, origin);
                var indexer = new InterfaceIndexerSymbol(specialized, indexerType, parameters,
                    source.IsReadonly, SymbolOrigin.CompilerGenerated, source.Documentation);
                indexer.SetGenericSpecialization(source);
                FunctionSymbol? getter = source.Getter is null ? null :
                    SpecializeInterfaceFunction(source.Getter, indexer, substitutions, origin);
                FunctionSymbol? setter = source.Setter is null ? null :
                    SpecializeInterfaceFunction(source.Setter, indexer, substitutions, origin);
                indexer.SetAccessors(getter, setter);
                indexers.Add(indexer);
            }
            specialized.SetIndexers(indexers.ToImmutable());
            specialized.SetMethodSlots(specialized.AllMethods);
            _completedInterfaces.Add(specialized);
            if (_publishSpecializations && specialized.IsConcreteType)
                specialized.ContainingNamespace.TryDeclareType(specialized);
        }
        finally
        {
            _resolvingInterfaces.Remove(specialized);
        }
    }

    private FunctionSymbol SpecializeInterfaceFunction(FunctionSymbol source, Symbol owner,
        IReadOnlyDictionary<GenericParameterSymbol, TypeSymbol> substitutions, TextLocation origin)
    {
        FunctionSymbol specialized = SpecializeFunction(source, owner,
            Substitute(source.ReturnType, substitutions, origin),
            SubstituteParameters(source.Parameters, substitutions, origin));
        specialized.SetOriginalDefinition(source);
        specialized.SetReceiverMoveEffects(source.ReceiverMoveEffects);
        specialized.SetReferenceReturnOrigins(source.ReferenceReturnOrigins);
        specialized.ResultLifetimeDependencies = source.ResultLifetimeDependencies;
        specialized.LifetimeStores = source.LifetimeStores;
        specialized.IsAsync = source.IsAsync;
        specialized.ReturnsResumableOperation = source.ReturnsResumableOperation;
        specialized.CreatesResumableOperation = source.CreatesResumableOperation;
        specialized.SetSharedReturnOrigins(source.SharedReturnOrigins);
        specialized.SetReferenceFieldOrigins(source.ReferenceFieldOrigins);
        return specialized;
    }

    private void EnsureFields(StructTypeSymbol specialized)
    {
        GenericStructSpecializationState state = _states[specialized];
        if (state >= GenericStructSpecializationState.FieldsResolved ||
            state == GenericStructSpecializationState.ResolvingFields)
            return;

        _states[specialized] = GenericStructSpecializationState.ResolvingFields;
        StructTypeSymbol definition = specialized.GenericDefinition!;
        IReadOnlyDictionary<GenericParameterSymbol, TypeSymbol> substitutions = _substitutions[specialized];
        if (definition.BaseType is not null &&
            Substitute(definition.BaseType, substitutions, _originLocations[specialized]) is StructTypeSymbol baseType)
            specialized.SetBaseType(baseType);
        specialized.SetInterfaces(definition.Interfaces.Select(@interface =>
            Substitute(@interface, substitutions, _originLocations[specialized]))
            .OfType<InterfaceTypeSymbol>().ToImmutableArray());
        if (definition.HasVirtualDispatch) specialized.SetHasVirtualDispatch();

        specialized.SetFields(definition.Fields.Select(field =>
            SpecializeField(field, specialized, substitutions)).ToImmutableArray());
        specialized.SetStaticFields(definition.StaticFields.Select(field =>
            SpecializeField(field, specialized, substitutions)).ToImmutableArray());
        specialized.SetConstants([]);
        _states[specialized] = GenericStructSpecializationState.FieldsResolved;
    }

    private void EnsureConstants(StructTypeSymbol specialized)
    {
        EnsureFields(specialized);
        if (_states[specialized] < GenericStructSpecializationState.FieldsResolved ||
            !_constantsCompleted.Add(specialized))
            return;

        StructTypeSymbol definition = specialized.GenericDefinition!;
        IReadOnlyDictionary<GenericParameterSymbol, TypeSymbol> substitutions = _substitutions[specialized];
        ImmutableArray<ConstantSymbol> constants = definition.Constants.Select(source =>
        {
            var result = new ConstantSymbol(source.Name,
                Substitute(source.Type, substitutions, _originLocations[specialized]), specialized,
                null, false, SymbolOrigin.CompilerGenerated, source.Documentation,
                source.Implementation, source.Accessibility);
            result.SetGenericSpecialization(source);
            return result;
        }).ToImmutableArray();
        specialized.SetConstants(constants);
        _constantsCompletedCallback?.Invoke(specialized);
    }

    internal void EnsureMembers(StructTypeSymbol specialized)
    {
        EnsureFields(specialized);
        GenericStructSpecializationState state = _states[specialized];
        if (state < GenericStructSpecializationState.FieldsResolved)
            return;
        if (state >= GenericStructSpecializationState.MembersResolved ||
            state == GenericStructSpecializationState.ResolvingMembers)
            return;

        _states[specialized] = GenericStructSpecializationState.ResolvingMembers;
        StructTypeSymbol definition = specialized.GenericDefinition!;
        IReadOnlyDictionary<GenericParameterSymbol, TypeSymbol> substitutions = _substitutions[specialized];

        var methods = ImmutableArray.CreateBuilder<FunctionSymbol>();
        var properties = ImmutableArray.CreateBuilder<PropertySymbol>();
        foreach (PropertySymbol source in definition.Properties)
        {
            TypeSymbol propertyType = Substitute(source.Type, substitutions, _originLocations[specialized]);
            var property = new PropertySymbol(source.Name, specialized, propertyType, source.Accessibility,
                source.IsStatic, source.IsReadonly, source.IsVirtual, source.IsOverride, source.IsAbstract,
                SymbolOrigin.CompilerGenerated, source.Documentation, source.Implementation);
            property.SetGenericSpecialization(source);
            FunctionSymbol? getter = source.Getter is null ? null : SpecializeFunction(source.Getter,
                property, propertyType, []);
            FunctionSymbol? setter = source.Setter is null ? null : SpecializeFunction(source.Setter,
                property, BuiltinTypes.Void, [new ParameterSymbol("value", propertyType, 0)]);
            property.SetAccessors(getter, setter);
            properties.Add(property);
            AddFunction(source.Getter, getter, specialized, methods);
            AddFunction(source.Setter, setter, specialized, methods);
        }
        specialized.SetProperties(properties.ToImmutable());

        var indexers = ImmutableArray.CreateBuilder<IndexerSymbol>();
        foreach (IndexerSymbol source in definition.Indexers)
        {
            TypeSymbol indexerType = Substitute(source.Type, substitutions, _originLocations[specialized]);
            ImmutableArray<ParameterSymbol> parameters = SubstituteParameters(source.Parameters, substitutions,
                _originLocations[specialized]);
            var indexer = new IndexerSymbol(specialized, indexerType, parameters, source.Accessibility,
                source.IsStatic, source.IsReadonly, source.IsVirtual, source.IsOverride, source.IsAbstract,
                SymbolOrigin.CompilerGenerated, source.Documentation, source.Implementation);
            indexer.SetGenericSpecialization(source);
            FunctionSymbol? getter = source.Getter is null ? null : SpecializeFunction(source.Getter,
                indexer, indexerType, parameters);
            FunctionSymbol? setter = source.Setter is null ? null : SpecializeFunction(source.Setter,
                indexer, BuiltinTypes.Void,
                [.. parameters, new ParameterSymbol("value", indexerType, parameters.Length)]);
            indexer.SetAccessors(getter, setter);
            indexers.Add(indexer);
            AddFunction(source.Getter, getter, specialized, methods);
            AddFunction(source.Setter, setter, specialized, methods);
        }
        specialized.SetIndexers(indexers.ToImmutable());

        foreach (FunctionSymbol source in definition.Methods.Where(method => !method.IsAccessor))
        {
            var method = SpecializeFunction(source, specialized,
                Substitute(source.ReturnType, substitutions, _originLocations[specialized]),
                SubstituteParameters(source.Parameters, substitutions, _originLocations[specialized]));
            if (method.AllocationOperation == AllocationOperation.Construct &&
                methods.Any(previous => previous.AllocationOperation == AllocationOperation.Construct &&
                    previous.HasSameOverloadSignature(method)))
                _diagnostics.Report(_originLocations[specialized],
                    $"allocation context constructors of '{specialized.ToDisplayString()}' have identical signatures after generic substitution",
                    DiagnosticIds.InvalidOverload);
            AddFunction(source, method, specialized, methods);
        }
        specialized.SetMethods(methods.ToImmutable());

        ImmutableArray<FunctionSymbol> constructors = definition.Constructors.Select(source =>
        {
            var constructor = SpecializeFunction(source, specialized, BuiltinTypes.Void,
                SubstituteParameters(source.Parameters, substitutions, _originLocations[specialized]));
            constructor.SetGenericSpecialization(source, specialized.TypeArguments);
            _specializedFunctions.Add((source, specialized), constructor);
            return constructor;
        }).ToImmutableArray();
        specialized.SetConstructors(constructors);

        if (definition.Destructor is { } sourceDestructor)
        {
            var destructor = SpecializeFunction(sourceDestructor, specialized, BuiltinTypes.Void, []);
            destructor.SetGenericSpecialization(sourceDestructor, specialized.TypeArguments);
            specialized.SetDestructor(destructor);
            _specializedFunctions.Add((sourceDestructor, specialized), destructor);
        }

        // The specialized base already owns its finalized virtual metadata.
        // Preserve those inherited slot identities and replace only slots whose
        // implementation is declared by this generic definition.
        var virtualMethods = specialized.BaseType?.VirtualMethods.ToBuilder() ??
            ImmutableArray.CreateBuilder<FunctionSymbol>();
        foreach (FunctionSymbol source in definition.VirtualMethods)
        {
            if (source.VTableSlot is not int slot ||
                !_specializedFunctions.TryGetValue((source, specialized), out FunctionSymbol? target))
                continue;
            target.SetVTableSlot(slot);
            if (slot < virtualMethods.Count)
                virtualMethods[slot] = target;
            else if (slot == virtualMethods.Count)
                virtualMethods.Add(target);
        }
        specialized.SetVirtualMethods(virtualMethods.ToImmutable());
        _states[specialized] = GenericStructSpecializationState.MembersResolved;
    }

    private void AddFunction(FunctionSymbol? source, FunctionSymbol? specialized, StructTypeSymbol owner,
        ImmutableArray<FunctionSymbol>.Builder methods)
    {
        if (source is null || specialized is null) return;
        specialized.SetOriginalDefinition(source);
        methods.Add(specialized);
        _specializedFunctions.Add((source, owner), specialized);
    }

    private FieldSymbol SpecializeField(FieldSymbol source, StructTypeSymbol owner,
        IReadOnlyDictionary<GenericParameterSymbol, TypeSymbol> substitutions)
    {
        var field = new FieldSymbol(source.Name, owner,
            Substitute(source.Type, substitutions, _originLocations[owner]), source.Ordinal,
            source.Accessibility, source.IsStatic, source.IsReadonly, source.IsThreadLocal,
            source.HasInitializer, source.ConstantValue, SymbolOrigin.CompilerGenerated, source.Documentation,
            source.Implementation) { IsAllocatorField = source.IsAllocatorField };
        field.SetGenericSpecialization(source);
        return field;
    }

    private FunctionSymbol SpecializeFunction(FunctionSymbol source, Symbol owner,
        TypeSymbol returnType, ImmutableArray<ParameterSymbol> parameters)
    {
        string name = source.FunctionKind == FunctionKind.Constructor && owner is StructTypeSymbol structure
            ? structure.Name : source.Name;
        var function = new FunctionSymbol(name, owner, source.FunctionKind, returnType, parameters,
            source.Accessibility, source.IsStatic, source.IsReadonly, source.IsVirtual,
            source.IsOverride, source.IsAbstract, source.IsExtern, source.IsExport,
            source.IsDefinition, source.DelegatesToThisConstructor, origin: SymbolOrigin.CompilerGenerated,
            documentation: source.Documentation, implementation: source.Implementation,
            accessorKind: source.AccessorKind, operatorKind: source.OperatorKind) { IsAsync = source.IsAsync };
        if (owner is StructTypeSymbol specialized && _originLocations.TryGetValue(specialized, out var location))
            function.SpecializationOrigin = location;
        return function;
    }

    private void EnsureConstraintsValidated(StructTypeSymbol specialized)
    {
        if (_states[specialized] >= GenericStructSpecializationState.ConstraintsValidated)
            return;
        EnsureMembers(specialized);
        if (_states[specialized] < GenericStructSpecializationState.MembersResolved ||
            _states[specialized] == GenericStructSpecializationState.ValidatingConstraints)
            return;

        StructTypeSymbol definition = specialized.GenericDefinition!;
        if (MustDeferStructuralConstraintValidation(definition, specialized))
            return;
        _states[specialized] = GenericStructSpecializationState.ValidatingConstraints;
        bool isValid = true;
        IReadOnlyDictionary<GenericParameterSymbol, TypeSymbol> substitutions = _substitutions[specialized];
        TypeSymbol SubstituteConstraint(TypeSymbol type) =>
            Substitute(type, substitutions, _originLocations[specialized]);
        for (int index = 0; index < specialized.TypeArguments.Length; index++)
        {
            if (specialized.TypeArguments[index] is GenericParameterSymbol argumentParameter)
            {
                foreach (GenericConstraintSymbol required in definition.TypeParameters[index].Constraints)
                {
                    GenericConstraintSymbol effective =
                        GenericConstraintGuarantees.Substitute(required, SubstituteConstraint);
                    if (GenericConstraintGuarantees.IsGuaranteed(argumentParameter, effective)) continue;
                    isValid = false;
                    _diagnostics.Report(_originLocations[specialized],
                        $"constraints for '{argumentParameter.Name}' do not guarantee '{effective.Target.Name}' required by '{definition.Name}'" +
                        GenericConstraintGuarantees.GetFailureDetail(argumentParameter, effective),
                        DiagnosticIds.GenericConstraintNotSatisfied);
                }
                continue;
            }
            GenericConstraintValidationResult validation =
                _constraintValidator.Validate(definition.TypeParameters[index], specialized.TypeArguments[index],
                    SubstituteConstraint);
            if (validation.IsValid) continue;
            isValid = false;
            GenericConstraintDiagnostics.Report(_diagnostics, _originLocations[specialized], definition.TypeParameters[index],
                specialized.TypeArguments[index], validation);
        }
        if (isValid && specialized.IsConcreteType && _publishSpecializations)
            specialized.ContainingNamespace.TryDeclareType(specialized);
        if (!isValid)
            _invalidConstraintSpecializations.Add(specialized);
        _states[specialized] = GenericStructSpecializationState.ConstraintsValidated;
    }

    private bool MustDeferStructuralConstraintValidation(StructTypeSymbol definition,
        StructTypeSymbol specialized)
    {
        for (int index = 0; index < specialized.TypeArguments.Length; index++)
        {
            if (!definition.TypeParameters[index].Constraints.Any(constraint =>
                    constraint.Kind == GenericConstraintKind.StructuralTemplate))
                continue;
            if (specialized.TypeArguments[index] is StructTypeSymbol { GenericDefinition: not null } candidate &&
                _states.TryGetValue(candidate, out GenericStructSpecializationState candidateState) &&
                candidateState < GenericStructSpecializationState.MembersResolved)
                return true;
        }
        return false;
    }

    private ImmutableArray<ParameterSymbol> SubstituteParameters(ImmutableArray<ParameterSymbol> parameters,
        IReadOnlyDictionary<GenericParameterSymbol, TypeSymbol> substitutions, TextLocation origin) => parameters.Select(parameter =>
        new ParameterSymbol(parameter.Name, Substitute(parameter.Type, substitutions, origin), parameter.Ordinal,
            parameter.IsReadonly)).ToImmutableArray();

    internal TypeSymbol Substitute(TypeSymbol type,
        IReadOnlyDictionary<GenericParameterSymbol, TypeSymbol> substitutions, TextLocation? origin = null) => type switch
    {
        GenericParameterSymbol parameter when substitutions.TryGetValue(parameter, out TypeSymbol? replacement) => replacement,
        StructTypeSymbol { GenericDefinition: not null } constructed => SubstituteConstructed(constructed, substitutions, origin),
        InterfaceTypeSymbol { GenericDefinition: not null } constructed =>
            SubstituteConstructed(constructed, substitutions, origin),
        PointerTypeSymbol pointer => _types.PointerTo(Substitute(pointer.ElementType, substitutions, origin), pointer.IsReadonly),
        FunctionPointerTypeSymbol function => _types.FunctionPointer(
            Substitute(function.ReturnType, substitutions, origin),
            function.ParameterTypes.Select(parameter => Substitute(parameter, substitutions, origin))),
        FunctionValueTypeSymbol function => _types.FunctionValue(
            Substitute(function.ReturnType, substitutions, origin),
            function.ParameterTypes.Select(parameter => Substitute(parameter, substitutions, origin))),
        ReferenceTypeSymbol reference => _types.ReferenceTo(Substitute(reference.ElementType, substitutions, origin), reference.IsReadonly),
        ArrayTypeSymbol array => _types.ArrayOf(Substitute(array.ElementType, substitutions, origin), array.Rank),
        AtomicTypeSymbol atomic => SubstituteAtomic(atomic, substitutions, origin),
        UniqueTypeSymbol unique => SubstituteUnique(unique, substitutions, origin),
        SharedTypeSymbol shared => SubstituteOwnership(shared, substitutions, origin),
        WeakTypeSymbol weak => SubstituteOwnership(weak, substitutions, origin),
        StorageTypeSymbol storage => SubstituteStorage(storage, substitutions, origin),
        PinTypeSymbol pin => _types.PinOf(Substitute(pin.ElementType, substitutions, origin)),
        _ => type,
    };

    private TypeSymbol SubstituteAtomic(AtomicTypeSymbol atomic,
        IReadOnlyDictionary<GenericParameterSymbol, TypeSymbol> substitutions, TextLocation? origin)
    {
        TypeSymbol element = Substitute(atomic.ElementType, substitutions, origin);
        if (AtomicTypeRules.ValidateElement(element) is not { } failure) return _types.AtomicOf(element);
        if (origin is { } location)
            _diagnostics.Report(location, failure.Message, failure.Id);
        return BuiltinTypes.Error;
    }

    private TypeSymbol SubstituteUnique(UniqueTypeSymbol unique,
        IReadOnlyDictionary<GenericParameterSymbol, TypeSymbol> substitutions, TextLocation? origin)
    {
        UniqueTypeSymbol result = _types.UniqueOf(Substitute(unique.ElementType, substitutions, origin));
        if (unique.CompleteDestructor is { } sourceDestructor)
            _types.EnsureUniqueDestructor(result, sourceDestructor.ContainingNamespace, sourceDestructor.Origin);
        return result;
    }

    private TypeSymbol SubstituteStorage(StorageTypeSymbol storage,
        IReadOnlyDictionary<GenericParameterSymbol, TypeSymbol> substitutions, TextLocation? origin)
    {
        TypeSymbol element = Substitute(storage.ElementType, substitutions, origin);
        // Preserve the imported destructor association when substitution does not
        // change the storage type; a new factory instance would duplicate its symbol.
        if (TypeIdentity.AreSame(element, storage.ElementType)) return storage;
        StorageTypeSymbol result = _types.StorageOf(element);
        if (storage.CompleteDestructor is { } sourceDestructor)
            _types.EnsureStorageDestructor(result, _resolveNamespace(sourceDestructor.ContainingNamespace),
                SymbolOrigin.CompilerGenerated);
        return result;
    }

    private TypeSymbol SubstituteOwnership(OwnershipTypeSymbol ownership,
        IReadOnlyDictionary<GenericParameterSymbol, TypeSymbol> substitutions, TextLocation? origin)
    {
        TypeSymbol element = Substitute(ownership.ElementType, substitutions, origin);
        OwnershipTypeSymbol result = ownership switch
        {
            SharedTypeSymbol => _types.SharedOf(element),
            WeakTypeSymbol => _types.WeakOf(element),
            _ => throw new InvalidOperationException(),
        };
        if (ownership.CompleteDestructor is { } sourceDestructor)
            _types.EnsureOwnershipDestructor(result, sourceDestructor.ContainingNamespace, sourceDestructor.Origin);
        return result;
    }

    private TypeSymbol SubstituteConstructed(StructTypeSymbol constructed,
        IReadOnlyDictionary<GenericParameterSymbol, TypeSymbol> substitutions, TextLocation? origin)
    {
        ImmutableArray<TypeSymbol> arguments = constructed.TypeArguments
            .Select(argument => Substitute(argument, substitutions, origin)).ToImmutableArray();
        if (arguments.Zip(constructed.TypeArguments).All(pair => TypeIdentity.AreSame(pair.First, pair.Second)))
            return constructed;
        TextLocation location = origin ?? (constructed.Locations is { IsEmpty: false } locations
            ? locations[0]
            : TextLocation.None);
        return (TypeSymbol?)GetOrCreate(constructed.GenericDefinition!, arguments, location) ?? BuiltinTypes.Error;
    }

    private TypeSymbol SubstituteConstructed(InterfaceTypeSymbol constructed,
        IReadOnlyDictionary<GenericParameterSymbol, TypeSymbol> substitutions, TextLocation? origin)
    {
        ImmutableArray<TypeSymbol> arguments = constructed.TypeArguments
            .Select(argument => Substitute(argument, substitutions, origin)).ToImmutableArray();
        if (arguments.Zip(constructed.TypeArguments).All(pair => TypeIdentity.AreSame(pair.First, pair.Second)))
            return constructed;
        TextLocation location = origin ?? (constructed.Locations is { IsEmpty: false } locations
            ? locations[0]
            : TextLocation.None);
        return (TypeSymbol?)GetOrCreate(constructed.GenericDefinition!, arguments, location) ?? BuiltinTypes.Error;
    }
}
