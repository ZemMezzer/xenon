using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Xenon.Compiler.Diagnostics;
using Xenon.Compiler.Semantics.Binding;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;

namespace Xenon.Compiler.Semantics;

/// <summary>An immutable, tooling-facing semantic snapshot for a compilation.</summary>
public sealed class SemanticModel
{
    private readonly ImmutableArray<SyntaxTree> _syntaxTrees;
    private readonly SemanticInfoStore _semanticInfo;
    private readonly SyntaxTree? _primaryTree;

    internal SemanticModel(NamespaceSymbol globalNamespace, TypeFactory typeFactory,
        ImmutableArray<BoundFunction> functions, ImmutableArray<Diagnostic> semanticDiagnostics,
        ImmutableArray<SyntaxTree> syntaxTrees, SemanticInfoStore semanticInfo,
        GenericImplementationStore? genericImplementations = null,
        bool requiresTargetLayout = false, SyntaxTree? primaryTree = null, IReadOnlyDictionary<BoundExpression, TextLocation>? expressionLocations = null)
    {
        GlobalNamespace = globalNamespace;
        TypeFactory = typeFactory;
        Functions = functions;
        SemanticDiagnostics = semanticDiagnostics;
        _syntaxTrees = syntaxTrees;
        _semanticInfo = semanticInfo;
        _primaryTree = primaryTree;
        GenericImplementations = genericImplementations ?? GenericImplementationStore.Empty;
        Diagnostics = syntaxTrees.SelectMany(tree => tree.Diagnostics).Concat(semanticDiagnostics).ToImmutableArray();
        RequiresTargetLayout = requiresTargetLayout;
        ExpressionLocations = expressionLocations?.ToImmutableDictionary(ReferenceEqualityComparer.Instance) ??
            ImmutableDictionary<BoundExpression, TextLocation>.Empty;
    }

    public NamespaceSymbol GlobalNamespace { get; }
    public TypeFactory TypeFactory { get; }
    public IReadOnlyDictionary<BoundExpression, TextLocation> ExpressionLocations { get; }
    public ImmutableArray<BoundFunction> Functions { get; }
    public ImmutableArray<Diagnostic> SemanticDiagnostics { get; }
    public ImmutableArray<Diagnostic> Diagnostics { get; }
    public bool RequiresTargetLayout { get; }
    public GenericImplementationStore GenericImplementations { get; }
    public SyntaxTree? SyntaxTree => _primaryTree;

    internal SemanticModel WithAdditionalDiagnostics(ImmutableArray<Diagnostic> diagnostics) => diagnostics.IsEmpty
        ? this : new(GlobalNamespace, TypeFactory, Functions, SemanticDiagnostics.AddRange(diagnostics),
            _syntaxTrees, _semanticInfo, GenericImplementations, RequiresTargetLayout, _primaryTree, ExpressionLocations);

    internal SemanticModel ForTree(SyntaxTree tree) => new(GlobalNamespace, TypeFactory, Functions,
        SemanticDiagnostics, _syntaxTrees, _semanticInfo, GenericImplementations, RequiresTargetLayout, tree, ExpressionLocations);

    public Symbol? GetDeclaredSymbol(SyntaxNode declaration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        cancellationToken.ThrowIfCancellationRequested();
        return _semanticInfo.Declarations.GetValueOrDefault(declaration);
    }

    public SymbolInfo GetSymbolInfo(SyntaxNode syntax, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(syntax);
        cancellationToken.ThrowIfCancellationRequested();
        if (_semanticInfo.Symbols.TryGetValue(syntax, out SymbolInfo info)) return info;
        if (_semanticInfo.Declarations.TryGetValue(syntax, out Symbol? declared))
            return SymbolInfo.FromSymbol(declared);
        return syntax is TypeSyntax && _semanticInfo.Types.TryGetValue(syntax, out TypeInfo typeInfo) &&
            TryGetDeclaredType(typeInfo.Type, out DeclaredTypeSymbol type)
            ? SymbolInfo.FromSymbol(type) : SymbolInfo.None;
    }

    public SymbolInfo GetConversionSymbolInfo(SyntaxNode syntax, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(syntax);
        cancellationToken.ThrowIfCancellationRequested();
        return _semanticInfo.Conversions.GetValueOrDefault(syntax, SymbolInfo.None);
    }

    /// <summary>Constructors callable from the base or this initializer, including during error recovery.</summary>
    public ImmutableArray<FunctionSymbol> GetConstructorInitializerCandidates(ConstructorDeclarationSyntax initializer,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(initializer);
        cancellationToken.ThrowIfCancellationRequested();
        if (initializer.BaseKeyword is null ||
            GetDeclaredSymbol(initializer, cancellationToken) is not FunctionSymbol { ContainingStruct: { } owner } caller)
            return [];
        StructTypeSymbol? receiver = initializer.HasThisInitializer ? owner : owner.BaseType;
        return receiver is null ? [] : [.. receiver.Constructors.Where(candidate =>
            !ReferenceEquals(candidate, caller) && AccessibilityRules.IsAccessible(candidate, caller))];
    }

    public TypeInfo GetTypeInfo(SyntaxNode syntax, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(syntax);
        cancellationToken.ThrowIfCancellationRequested();
        return _semanticInfo.Types.GetValueOrDefault(syntax,
            new TypeInfo(BuiltinTypes.Error, BuiltinTypes.Error));
    }

    public ReceiverInfo? GetReceiverInfo(ExpressionSyntax receiver, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        cancellationToken.ThrowIfCancellationRequested();
        return _semanticInfo.Receivers.TryGetValue(receiver, out ReceiverInfo info) ? info : null;
    }

    /// <summary>Resolves the exact semantic identity under an editor position.</summary>
    public SymbolInfo GetSymbolInfoAtPosition(SyntaxTree tree, int position,
        CancellationToken cancellationToken = default) => GetLocatedSymbolInfo(tree, position, cancellationToken).Info;

    /// <summary>Returns the visible occurrence at the cursor, also accepting a cursor just after its spelling.</summary>
    public (Symbol Symbol, TextSpan Span)? GetEditorSymbolAtPosition(SyntaxTree tree, int position,
        CancellationToken cancellationToken = default) => GetEditorSymbolAtPosition(tree, position, false, cancellationToken);

    public (Symbol Symbol, TextSpan Span)? GetEditorSymbolAtPosition(SyntaxTree tree, int position,
        bool useSpellingIdentity, CancellationToken cancellationToken = default)
    {
        var match = GetLocatedSymbolInfo(tree, position, cancellationToken, useSpellingIdentity);
        if (match.Info.Symbol is null && position > 0)
        {
            SyntaxKind? kind = tree.GetTokenAtPosition(position)?.Kind;
            bool operatorToken = kind is { } token && (SyntaxFacts.GetUnaryOperatorPrecedence(token) != 0 ||
                SyntaxFacts.GetBinaryOperatorPrecedence(token) != 0 || SyntaxFacts.IsAssignmentOperator(token) ||
                token is SyntaxKind.SwapToken or SyntaxKind.CompareExchangeArrowToken);
            if (!operatorToken || !SyntaxNavigator.DescendantNodesAndSelf(tree.Root).OfType<ExpressionSyntax>()
                .Where(expression => expression is BinaryExpressionSyntax or UnaryExpressionSyntax or PostfixUnaryExpressionSyntax
                    or AssignmentExpressionSyntax or SwapExpressionSyntax or CompareExchangeExpressionSyntax)
                .Any(expression => SyntaxNavigator.GetExpressionToken(expression).Location.Span.Start == position ||
                    expression is CompareExchangeExpressionSyntax exchange && exchange.ArrowToken.Location.Span.Start == position))
                match = GetLocatedSymbolInfo(tree, position - 1, cancellationToken, useSpellingIdentity);
        }
        Symbol? symbol = match.Info.Symbol is DeclaredTypeSymbol type ? type.GetOriginalDefinition() : match.Info.Symbol;
        return symbol is not null && EditorSymbolClassifier.IsEditorVisible(symbol)
            ? (symbol, match.Span) : null;
    }

    private (SymbolInfo Info, TextSpan Span) GetLocatedSymbolInfo(SyntaxTree tree, int position,
        CancellationToken cancellationToken, bool useSpellingIdentity = false)
    {
        ArgumentNullException.ThrowIfNull(tree);
        EnsureTree(tree);
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(position, tree.Source.Length);
        cancellationToken.ThrowIfCancellationRequested();

        var matches = _semanticInfo.Symbols
            .Select(pair => (Pair: pair, Location: TryGetReferenceLocation(pair.Key, out TextLocation location)
                ? location : (TextLocation?)null))
            .Where(item => item.Location is { } location &&
                location.Source.FileId == tree.Source.FileId &&
                IsPositionMatch(location.Span, position))
            .Select(item => (Info: useSpellingIdentity && item.Pair.Value.Symbol is { } bound
                ? item.Pair.Value with { Symbol = GetSpellingSymbol(item.Pair.Key, bound) } : item.Pair.Value,
                Span: item.Location!.Value.Span))
            .Concat(_semanticInfo.ExplicitReferences
                .Where(reference => reference.Location.Source.FileId == tree.Source.FileId &&
                    IsPositionMatch(reference.Location.Span, position))
                .Select(reference => (Info: SymbolInfo.FromSymbol(reference.Symbol),
                    Span: reference.Location.Span)))
            .Concat(_semanticInfo.Declarations
                .SelectMany(pair => pair.Value.DeclaringSyntaxReferences
                    .Where(reference => ReferenceEquals(reference.Declaration, pair.Key) &&
                        reference.Source.FileId == tree.Source.FileId)
                    .Select(reference => (Info: SymbolInfo.FromSymbol(pair.Value), Span: reference.Span)))
                .Where(item => IsPositionMatch(item.Span, position)))
            .Concat(_semanticInfo.Types
                .Where(pair => pair.Key is TypeSyntax && !IsLifetimeOrOwnershipModifierSyntax(pair.Key) &&
                    TryGetDeclaredType(pair.Value.Type, out _) &&
                    TryGetReferenceLocation(pair.Key, out TextLocation location) &&
                    location.Source.FileId == tree.Source.FileId &&
                    IsPositionMatch(location.Span, position))
                .Select(pair =>
                {
                    _ = TryGetDeclaredType(pair.Value.Type, out DeclaredTypeSymbol type);
                    _ = TryGetReferenceLocation(pair.Key, out TextLocation location);
                    return (Info: SymbolInfo.FromSymbol(useSpellingIdentity ? GetSpellingSymbol(pair.Key, type!) : type!),
                        Span: location.Span);
                }))
            .OrderBy(item => item.Span.Length)
            .ThenByDescending(item => item.Info.Symbol is not null)
            .ToArray();
        var resolved = matches.FirstOrDefault(item => item.Info.Symbol is not null);
        return resolved.Info.Symbol is not null ? resolved : matches.FirstOrDefault();

        static bool IsPositionMatch(TextSpan span, int value) => value >= span.Start &&
            (value < span.End || span.Length == 0 && value == span.Start);
    }

    public SymbolInfo GetSymbolInfoAtPosition(int position,
        CancellationToken cancellationToken = default) =>
        GetSymbolInfoAtPosition(_primaryTree ?? throw new InvalidOperationException(
            "Use the SyntaxTree overload for a multi-file compilation."), position, cancellationToken);

    /// <summary>All explicit declarations contributed by the selected source tree.</summary>
    public ImmutableArray<Symbol> GetDeclaredSymbols(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var seen = new HashSet<Symbol>(ReferenceEqualityComparer.Instance);
        IEnumerable<Symbol> symbols = _semanticInfo.Declarations.Values.Where(seen.Add);
        if (_primaryTree is not null)
            symbols = symbols.Where(symbol => symbol.DeclaringSyntaxReferences.Any(reference =>
                ReferenceEquals(reference.Source, _primaryTree.Source)));
        return symbols.OrderBy(symbol => symbol.Locations is { IsEmpty: false } locations
                ? locations[0].Span.Start
                : int.MaxValue)
            .ThenBy(symbol => symbol.QualifiedName, StringComparer.Ordinal).ToImmutableArray();
    }

    public ImmutableArray<Symbol> LookupSymbols(int position, CancellationToken cancellationToken = default) =>
        LookupSymbols(GetPrimarySource(), position, cancellationToken);

    public ImmutableArray<Symbol> LookupSymbols(SyntaxTree tree, int position,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        EnsureTree(tree);
        return LookupSymbols(tree.Source, position, cancellationToken);
    }

    /// <summary>
    /// User-visible symbols valid for ordinary unqualified source lookup at a position.
    /// Unlike raw scope inspection this applies callable context, inheritance,
    /// accessibility, static/instance, readonly, and compiler-generated filtering.
    /// </summary>
    public ImmutableArray<Symbol> GetCompletionSymbols(int position,
        CancellationToken cancellationToken = default) =>
        GetCompletionSymbols(_primaryTree ?? throw new InvalidOperationException(
            "Use the SyntaxTree overload for a multi-file compilation."), position, cancellationToken);

    public ImmutableArray<Symbol> GetCompletionSymbols(SyntaxTree tree, int position,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        EnsureTree(tree);
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(position, tree.Source.Length);
        cancellationToken.ThrowIfCancellationRequested();
        PositionScope[] scopes = GetScopes(tree.Source, position);
        var result = ImmutableArray.CreateBuilder<Symbol>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (PositionScope scope in scopes)
            foreach (VariableSymbol variable in scope.Variables)
            {
                bool visible = variable is ParameterSymbol || variable.Locations.IsEmpty ||
                    variable.Locations[0].Span.Start <= position;
                if (visible && variable.IsUserVisible && names.Add(variable.Name)) result.Add(variable);
            }

        FunctionSymbol? function = scopes.FirstOrDefault()?.Function;
        if (function is not null)
            foreach (GenericParameterSymbol parameter in function.TypeParameters)
                if (names.Add(parameter.Name)) result.Add(parameter);
        DeclaredTypeSymbol? lexicalType = function?.ContainingType ?? GetContainingTypeAtPosition(position);
        ImmutableArray<GenericParameterSymbol> typeParameters = lexicalType switch
        {
            StructTypeSymbol structure => structure.TypeParameters,
            InterfaceTypeSymbol contract => contract.TypeParameters,
            _ => [],
        };
        foreach (GenericParameterSymbol parameter in typeParameters)
            if (names.Add(parameter.Name)) result.Add(parameter);
        if (function?.ContainingType is DeclaredTypeSymbol containingType)
            foreach (IGrouping<string, Symbol> group in WithoutHiddenMethodOverloads(AllMembers(containingType))
                .Where(member => IsUnqualifiedCompletionMember(member, function))
                .Where(member => IsAccessible(member, containingType))
                .OrderBy(member => member.Name, StringComparer.Ordinal)
                .GroupBy(member => member.Name, StringComparer.Ordinal))
            {
                if (!names.Add(group.Key)) continue;
                if (group.First() is FunctionSymbol) result.AddRange(group.OfType<FunctionSymbol>());
                else result.Add(group.First());
            }

        if (_semanticInfo.FileScopes.TryGetValue(tree.Source, out FileSymbolScope? fileScope))
        {
            HashSet<string> shadowedNames = names.ToHashSet(StringComparer.Ordinal);
            var seenFileSymbols = new HashSet<Symbol>(ReferenceEqualityComparer.Instance);
            foreach (IGrouping<string, Symbol> group in fileScope.GetFileSymbols()
                .Where(EditorSymbolClassifier.IsEditorVisible)
                .OrderBy(symbol => symbol.QualifiedName, StringComparer.Ordinal)
                .GroupBy(symbol => symbol.Name, StringComparer.Ordinal))
            {
                if (shadowedNames.Contains(group.Key)) continue;
                foreach (Symbol symbol in group)
                    if (seenFileSymbols.Add(symbol)) result.Add(symbol);
                names.Add(group.Key);
            }
        }
        return result.Where(symbol => !EditorSymbolClassifier.HasReservedName(symbol)).ToImmutableArray();
    }

    public IEnumerable<FunctionSymbol> GetTaskCompletionOperators(SyntaxTree tree, int position,
        IReadOnlyList<Symbol> visible, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureTree(tree);
        if (GetScopes(tree.Source, position).FirstOrDefault()?.Function is not { } function) yield break;
        var types = visible.Select(symbol => symbol switch
        {
            VariableSymbol { IsReadonly: false } variable => variable.Type,
            FieldSymbol { IsReadonly: false } field => field.Type,
            _ => null,
        }).OfType<TypeSymbol>().Where(type => type is not ReferenceTypeSymbol { IsReadonly: true }).ToArray();
        foreach (var kind in new[] { OperatorKind.Resolve, OperatorKind.Reject })
        {
            foreach (var candidate in FunctionBodyBinder.DiscoverOperators(types, kind, function))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (OperatorFacts.ProtocolSignatureError(candidate) is null) yield return candidate;
            }
        }
    }

    public ImmutableArray<Symbol> GetUsingCompletionSymbols(SyntaxTree tree, UsingDirectiveSyntax directive,
        int position, CancellationToken cancellationToken = default)
    {
        EnsureTree(tree);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_semanticInfo.FileScopes.TryGetValue(tree.Source, out var scope)) return [];
        // A directive may refer only to imports and aliases bound earlier in this file.
        var preceding = tree.Root.Usings.TakeWhile(item => !ReferenceEquals(item, directive)).ToImmutableArray();
        var importScope = new FileSymbolScope(scope.GlobalNamespace, scope.ContainingNamespace, scope.TypeFactory);
        importScope.BindUsings(preceding, new DiagnosticBag());
        return importScope.GetUsingTargets(directive, position).ToImmutableArray();
    }

    public bool IsAccessibleAt(Symbol member, SyntaxTree tree, int position, TypeSymbol? receiverType = null)
    {
        EnsureTree(tree);
        Symbol context = (Symbol?)GetScopes(tree.Source, position).FirstOrDefault()?.Function ??
            (Symbol?)GetContainingTypeAtPosition(position) ??
            _semanticInfo.FileScopes.GetValueOrDefault(tree.Source)?.ContainingNamespace ?? GlobalNamespace;
        return AccessibilityRules.IsAccessible(member, context, receiverType as DeclaredTypeSymbol);
    }

    public ImmutableArray<Symbol> GetQualifiedTypeCompletions(SyntaxTree tree, IReadOnlyList<string> prefix,
        CancellationToken cancellationToken = default)
    {
        EnsureTree(tree);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_semanticInfo.FileScopes.TryGetValue(tree.Source, out var scope) ||
            scope.ResolveNamespaceForTooling(prefix) is not { } parent) return [];
        return [..scope.GetNamespaceSymbolsForTooling(parent).Where(symbol => symbol is TypeSymbol or NamespaceSymbol)];
    }

    public CompletionReceiverInfo GetCompletionReceiver(ExpressionSyntax receiver,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        cancellationToken.ThrowIfCancellationRequested();
        bool hasSemanticReceiver = _semanticInfo.Receivers.TryGetValue(receiver, out ReceiverInfo semanticReceiver) &&
            semanticReceiver.Type is not ErrorTypeSymbol;
        if (hasSemanticReceiver && !semanticReceiver.IsStatic)
            return new CompletionReceiverInfo(CompletionReceiverKind.Value, Type: semanticReceiver.Type);
        SourceText? source = SyntaxNavigator.GetTokens(receiver).FirstOrDefault()?.Location.Source;
        FileSymbolScope? fileScope = source is not null
            ? _semanticInfo.FileScopes.GetValueOrDefault(source) : null;
        string[]? dottedParts = TryGetDottedName(receiver, out string[] parts) ? parts : null;
        NamespaceSymbol? namespaceCandidate = fileScope is not null && dottedParts is not null
            ? fileScope.ResolveNamespaceForTooling(dottedParts) : null;
        TypeSymbol? typeCandidate = fileScope is not null && dottedParts is not null
            ? fileScope.ResolveTypeForTooling(dottedParts) : null;
        if (namespaceCandidate is not null && typeCandidate is not null)
            return new CompletionReceiverInfo(CompletionReceiverKind.Ambiguous);
        if (hasSemanticReceiver)
            return new CompletionReceiverInfo(CompletionReceiverKind.Type, Type: semanticReceiver.Type);
        if (_semanticInfo.Symbols.TryGetValue(receiver, out SymbolInfo symbolInfo))
        {
            if (symbolInfo.Symbol is NamespaceSymbol @namespace)
                return new CompletionReceiverInfo(CompletionReceiverKind.Namespace, Namespace: @namespace);
            if (symbolInfo.Symbol is TypeSymbol type)
                return new CompletionReceiverInfo(CompletionReceiverKind.Type, Type: type);
        }
        if (namespaceCandidate is not null)
            return new CompletionReceiverInfo(CompletionReceiverKind.Namespace, Namespace: namespaceCandidate);
        return typeCandidate is null ? default :
            new CompletionReceiverInfo(CompletionReceiverKind.Type, Type: typeCandidate);
    }

    public ImmutableArray<Symbol> GetCompletionSymbols(MemberAccessExpressionSyntax access, int position,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        CompletionReceiverInfo receiver = GetCompletionReceiver(access.Receiver, cancellationToken);
        if (access.OperatorToken.Kind == SyntaxKind.ArrowToken && receiver.Kind != CompletionReceiverKind.Value)
            return [];
        if (receiver.Kind == CompletionReceiverKind.Namespace && receiver.Namespace is not null)
        {
            SourceText? source = SyntaxNavigator.GetTokens(access).FirstOrDefault()?.Location.Source;
            if (source is not null && _semanticInfo.FileScopes.TryGetValue(source, out FileSymbolScope? fileScope))
                return fileScope.GetNamespaceSymbolsForTooling(receiver.Namespace)
                    .Where(symbol => !EditorSymbolClassifier.HasReservedName(symbol))
                    .OrderBy(symbol => symbol.Name, StringComparer.Ordinal)
                    .ThenBy(symbol => symbol.QualifiedName, StringComparer.Ordinal).ToImmutableArray();
            return [];
        }
        if (receiver.Type is null) return [];
        if (receiver.Kind == CompletionReceiverKind.Value &&
            _semanticInfo.Receivers.TryGetValue(access.Receiver, out ReceiverInfo value))
        {
            // Match the binder's implicit reference/lifetime conversions and its
            // special handling of this, which accepts both '.' and '->'.
            ExpressionSyntax receiverSyntax = access.Receiver;
            while (receiverSyntax is ParenthesizedExpressionSyntax parenthesized)
                receiverSyntax = parenthesized.Expression;
            bool requiresArrow = value.Type is PointerTypeSymbol or UniqueTypeSymbol or SharedTypeSymbol;
            bool isArrow = access.OperatorToken.Kind == SyntaxKind.ArrowToken;
            bool hasInstanceMembers = (receiverSyntax is ThisExpressionSyntax || isArrow == requiresArrow) &&
                !(isArrow && value.Type is WeakTypeSymbol);
            ImmutableArray<Symbol> members = hasInstanceMembers
                ? LookupMembers(value.Type, position, new MemberLookupOptions(MemberAccessKind.Instance,
                    IncludeInaccessible: false, IsReadonlyReceiver: value.IsReadonly), cancellationToken)
                : [];
            var source = access.OperatorToken.Location.Source;
            if (isArrow || value.Expression is null || !_semanticInfo.FileScopes.TryGetValue(source, out var scope))
                return members;
            Symbol context = (Symbol?)GetScopes(source, position).FirstOrDefault()?.Function ?? scope.ContainingNamespace;
            return members.AddRange(FunctionBodyBinder.GetExtensionCompletions(scope, context, value.Expression, cancellationToken));
        }
        return receiver.Kind == CompletionReceiverKind.Type
            ? LookupMembers(receiver.Type, position, new MemberLookupOptions(MemberAccessKind.Static), cancellationToken)
            : [];
    }

    private ImmutableArray<Symbol> LookupSymbols(SourceText source, int position, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(position, source.Length);
        cancellationToken.ThrowIfCancellationRequested();
        PositionScope[] scopes = GetScopes(source, position);
        var result = ImmutableArray.CreateBuilder<Symbol>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (PositionScope scope in scopes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (VariableSymbol variable in scope.Variables)
            {
                bool visible = variable is ParameterSymbol || variable.Locations.IsEmpty ||
                    variable.Locations[0].Span.Start <= position;
                if (visible && names.Add(variable.Name)) result.Add(variable);
            }
        }
        FunctionSymbol? function = scopes.FirstOrDefault()?.Function;
        DeclaredTypeSymbol? containingType = function is not null ? function.ContainingType : _semanticInfo.TypeRegions
            .Where(region => ReferenceEquals(region.Source, source) && Contains(region.Span, position, region.IncludeEnd))
            .OrderBy(region => region.Span.Length).Select(region => region.Type).FirstOrDefault();
        if (containingType is not null)
            AddVisibleGroups(containingType.GetMembers());
        if (_semanticInfo.FileScopes.TryGetValue(source, out FileSymbolScope? fileScope))
            AddVisibleGroups(fileScope.GetFileSymbols());
        return result.Where(symbol => !EditorSymbolClassifier.HasReservedName(symbol)).ToImmutableArray();

        void AddVisibleGroups(IEnumerable<Symbol> symbols)
        {
            foreach (IGrouping<string, Symbol> group in symbols
                         .OrderBy(symbol => symbol.QualifiedName, StringComparer.Ordinal)
                         .GroupBy(symbol => symbol.Name, StringComparer.Ordinal))
            {
                if (!names.Add(group.Key)) continue;
                Symbol[] overloads = group.OfType<FunctionSymbol>()
                    .DistinctBy(method => method.ToDisplayString(SymbolDisplayFormat.Signature)).Cast<Symbol>().ToArray();
                if (overloads.Length != 0) result.AddRange(overloads);
                else result.Add(group.First());
            }
        }
    }

    public ImmutableArray<Symbol> LookupMembers(TypeSymbol receiverType, int position,
        MemberLookupOptions options = default, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receiverType);
        cancellationToken.ThrowIfCancellationRequested();
        if (receiverType is ArrayTypeSymbol array)
            return options.AccessKind == MemberAccessKind.Static ? [] : _semanticInfo.GetArrayMembers(array).Cast<Symbol>()
                .OrderBy(member => member.Name, StringComparer.Ordinal).ToImmutableArray();
        GenericParameterSymbol? genericParameter = receiverType switch
        {
            GenericParameterSymbol parameter => parameter,
            PointerTypeSymbol { ElementType: GenericParameterSymbol parameter } => parameter,
            ReferenceTypeSymbol { ElementType: GenericParameterSymbol parameter } => parameter,
            UniqueTypeSymbol { ElementType: GenericParameterSymbol parameter } => parameter,
            SharedTypeSymbol { ElementType: GenericParameterSymbol parameter } => parameter,
            LifetimeModifierTypeSymbol { ElementType: GenericParameterSymbol parameter } => parameter,
            _ => null,
        };
        if (genericParameter is not null)
            return GenericConstraintMemberLookup.GetMembers(genericParameter)
                .Where(member => member.IsUserVisible && !EditorSymbolClassifier.HasReservedName(member))
                .Where(member => IsApplicableMember(member, options))
                .Where(member => options.IncludeInaccessible || IsAccessible(member,
                    GetContainingTypeAtPosition(position), null))
                .DistinctBy(member => member.ToDisplayString(SymbolDisplayFormat.Signature))
                .OrderBy(member => member.Name, StringComparer.Ordinal)
                .ThenBy(member => member.ToDisplayString(SymbolDisplayFormat.Signature), StringComparer.Ordinal)
                .ToImmutableArray();

        DeclaredTypeSymbol? type = receiverType switch
        {
            PointerTypeSymbol pointer => pointer.ElementType as DeclaredTypeSymbol,
            ReferenceTypeSymbol reference => reference.ElementType as DeclaredTypeSymbol,
            OwnershipTypeSymbol ownership when ownership is not WeakTypeSymbol =>
                ownership.ElementType as DeclaredTypeSymbol,
            LifetimeModifierTypeSymbol modifier => modifier.ElementType as DeclaredTypeSymbol,
            DeclaredTypeSymbol declared => declared,
            _ => null,
        };
        if (type is null) return [];
        DeclaredTypeSymbol? withinType = GetContainingTypeAtPosition(position);
        return WithoutHiddenMethodOverloads(AllMembers(type)).Distinct()
            .Where(member => member.IsUserVisible && !EditorSymbolClassifier.HasReservedName(member))
            .Where(member => IsApplicableMember(member, options))
            .Where(member => options.IncludeInaccessible || IsAccessible(member, withinType, type))
            .OrderBy(member => member.Name, StringComparer.Ordinal)
            .ThenBy(member => member.ToDisplayString(SymbolDisplayFormat.Signature), StringComparer.Ordinal)
            .ToImmutableArray();
    }

    public ImmutableArray<Symbol> LookupMembers(TypeSymbol receiverType,
        MemberLookupOptions options = default, CancellationToken cancellationToken = default) =>
        LookupMembers(receiverType, 0, options, cancellationToken);

    public ImmutableArray<Symbol> LookupMembers(ExpressionSyntax receiver, int position,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_semanticInfo.Receivers.TryGetValue(receiver, out ReceiverInfo info)) return [];
        return LookupMembers(info.Type, position,
            new MemberLookupOptions(
                info.IsStatic ? MemberAccessKind.Static : MemberAccessKind.Instance,
                IncludeInaccessible: false,
                IsReadonlyReceiver: info.IsReadonly),
            cancellationToken);
    }

    public ImmutableArray<Diagnostic> GetDiagnostics(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return FilterDiagnostics(null);
    }

    public ImmutableArray<Diagnostic> GetDiagnostics(TextSpan span, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return FilterDiagnostics(span);
    }

    /// <summary>
    /// Returns only successfully bound source occurrences. Candidate-only, ambiguous and
    /// unresolved nodes are deliberately excluded so tooling never treats spelling as identity.
    /// Compiler-provided setter value parameters are included because their references are
    /// explicit source tokens even though the parameter itself has no declaration token.
    /// </summary>
    public ImmutableArray<ResolvedSymbolReference> GetResolvedReferences(
        CancellationToken cancellationToken = default)
    {
        var result = ImmutableArray.CreateBuilder<ResolvedSymbolReference>();
        var seen = new HashSet<(Symbol Symbol, SourceFileId File, TextSpan Span)>(
            ResolvedReferenceIdentityComparer.Instance);
        foreach ((SyntaxNode syntax, SymbolInfo info) in _semanticInfo.Symbols)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (info.Symbol is not { } symbol || !IsReferenceableSymbol(symbol) ||
                !TryGetReferenceLocation(syntax, out TextLocation location) ||
                _primaryTree is not null && !ReferenceEquals(location.Source, _primaryTree.Source))
                continue;
            AddReference(GetSpellingSymbol(syntax, symbol), location,
                info.IsExtensionCall ? ResolvedReferenceKind.ExtensionCall : GetReferenceKind(syntax));
        }
        foreach (ResolvedSymbolReference reference in _semanticInfo.ExplicitReferences)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsReferenceableSymbol(reference.Symbol) ||
                _primaryTree is not null && !ReferenceEquals(reference.Location.Source, _primaryTree.Source))
                continue;
            AddReference(reference.Symbol, reference.Location, reference.Kind);
        }
        foreach ((SyntaxNode syntax, TypeInfo info) in _semanticInfo.Types)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (syntax is not TypeSyntax || IsLifetimeOrOwnershipModifierSyntax(syntax) ||
                !TryGetDeclaredType(info.Type, out DeclaredTypeSymbol symbol) ||
                !TryGetReferenceLocation(syntax, out TextLocation location) ||
                _primaryTree is not null && !ReferenceEquals(location.Source, _primaryTree.Source))
                continue;
            AddReference(GetSpellingSymbol(syntax, symbol), location, ResolvedReferenceKind.Type);
        }
        return result.OrderBy(item => item.Location.Source.Path, StringComparer.Ordinal)
            .ThenBy(item => item.Location.Span.Start).ThenBy(item => item.Location.Span.Length)
            .ThenBy(item => item.Symbol.QualifiedName, StringComparer.Ordinal).ToImmutableArray();

        void AddReference(Symbol symbol, TextLocation location, ResolvedReferenceKind kind)
        {
            if (seen.Add((symbol, location.Source.FileId, location.Span)))
                result.Add(new ResolvedSymbolReference(symbol, location, kind));
            if (symbol is FunctionSymbol { FunctionKind: FunctionKind.Constructor,
                    ContainingType: DeclaredTypeSymbol constructedType } &&
                seen.Add((constructedType, location.Source.FileId, location.Span)))
                result.Add(new ResolvedSymbolReference(constructedType, location, ResolvedReferenceKind.Type));
        }
    }

    // A type alias has its own editable spelling. Its target still provides type
    // information, constructor overload selection, hover and definition.
    private Symbol GetSpellingSymbol(SyntaxNode syntax, Symbol boundSymbol)
    {
        SyntaxToken? token = syntax switch
        {
            NamedTypeSyntax { NameParts.Length: 1 } name => name.NameToken,
            NameExpressionSyntax name => name.IdentifierToken,
            _ => null,
        };
        if (token is not null && _semanticInfo.FileScopes.TryGetValue(token.Location.Source, out var scope))
            return (Symbol?)scope.GetTypeAlias(token, boundSymbol) ?? boundSymbol;
        return syntax switch
        {
            CallExpressionSyntax call => GetSpellingSymbol(call.Target, boundSymbol),
            ParenthesizedExpressionSyntax group => GetSpellingSymbol(group.Expression, boundSymbol),
            NewExpressionSyntax allocation => GetSpellingSymbol(allocation.Type, boundSymbol),
            StructPositionalConstructionExpressionSyntax construction => GetSpellingSymbol(construction.Type, boundSymbol),
            UnaryTypeSyntax wrapper => GetSpellingSymbol(wrapper.ElementType, boundSymbol),
            _ => boundSymbol,
        };
    }

    private static bool IsReferenceableSymbol(Symbol symbol)
    {
        if (EditorSymbolClassifier.HasReservedName(symbol)) return false;
        Symbol sourceIdentity = symbol.GetOriginalDefinition();
        if (sourceIdentity.IsSourceDefined || sourceIdentity.Origin.Kind == SymbolOriginKind.Library) return true;
        if (symbol is SyntheticMemberSymbol or NamespaceSymbol) return true;
        if (symbol is not ParameterSymbol { Name: "value", ContainingSymbol: FunctionSymbol accessor })
            return false;
        return accessor.AccessorKind == AccessorKind.Setter;
    }

    /// <summary>The semantic type associated with a symbol for editor navigation.</summary>
    public static TypeSymbol? GetAssociatedType(Symbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        return symbol switch
        {
            DeclaredTypeSymbol type => type,
            FunctionSymbol { AllocationOperation: not AllocationOperation.None, ContainingType: not null } function =>
                function.ContainingType,
            FunctionSymbol { FunctionKind: FunctionKind.Constructor or FunctionKind.Destructor,
                ContainingType: not null } function => function.ContainingType,
            FunctionSymbol function => function.ReturnType,
            VariableSymbol variable => variable.Type,
            FieldSymbol field => field.Type,
            PropertySymbol property => property.Type,
            InterfacePropertySymbol property => property.Type,
            ConstantSymbol constant => constant.Type,
            IndexerSymbol indexer => indexer.Type,
            InterfaceIndexerSymbol indexer => indexer.Type,
            TemplateMethodRequirementSymbol method => method.ReturnType,
            TemplatePropertyRequirementSymbol property => property.Type,
            TemplateIndexerRequirementSymbol indexer => indexer.Type,
            SyntheticMemberSymbol member => member.Type,
            _ => null,
        };
    }

    public static DeclaredTypeSymbol? GetAssociatedDeclaredType(Symbol symbol)
    {
        TypeSymbol? type = symbol as TypeSymbol ?? GetAssociatedType(symbol);
        return type is not null && TryGetDeclaredType(type, out DeclaredTypeSymbol declared)
            ? declared : null;
    }

    /// <summary>Checks rename collisions against the exact semantic declaration scope/container.</summary>
    public bool HasRenameConflict(Symbol symbol, string newName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        cancellationToken.ThrowIfCancellationRequested();
        if (symbol is AliasSymbol alias && alias.Locations.FirstOrDefault().Source is { } source &&
            _semanticInfo.FileScopes.TryGetValue(source, out var scope))
            return scope.GetFileSymbols().Any(candidate => candidate.Name == newName && !ReferenceEquals(candidate, alias));
        if (symbol is ParameterSymbol parameter)
        {
            ImmutableArray<ParameterSymbol> parameters = parameter.ContainingSymbol switch
            {
                FunctionSymbol owner => owner.Parameters,
                IndexerSymbol owner => owner.Parameters,
                InterfaceIndexerSymbol owner => owner.Parameters,
                TemplateMethodRequirementSymbol owner => owner.Parameters,
                TemplateIndexerRequirementSymbol owner => owner.Parameters,
                TemplateConstructorRequirementSymbol owner => owner.Parameters,
                _ => [],
            };
            return parameters.Any(candidate =>
                !ReferenceEquals(candidate, parameter) && candidate.Name == newName) ||
                ScopeVariables(parameter).Any(candidate => candidate.Name == newName);
        }
        if (symbol is LocalVariableSymbol local)
            return ScopeVariables(local).Any(candidate => candidate.Name == newName);
        if (symbol.ContainingSymbol is DeclaredTypeSymbol containingType)
            return containingType.GetMembers().Any(candidate =>
                !ReferenceEquals(candidate, symbol) && ReferenceEquals(candidate.ContainingSymbol, containingType) &&
                (symbol is FunctionSymbol function && candidate is FunctionSymbol other
                    ? function.ConflictsWithOverloadName(other, newName)
                    : candidate.Name == newName));
        if (symbol.ContainingSymbol is EnumTypeSymbol enumeration)
            return enumeration.Members.Any(candidate => !ReferenceEquals(candidate, symbol) && candidate.Name == newName);
        if (symbol.ContainingSymbol is NamespaceSymbol @namespace)
        {
            IEnumerable<Symbol> siblings = symbol switch
            {
                DeclaredTypeSymbol => @namespace.Types,
                FunctionSymbol => @namespace.Functions,
                ConstantSymbol => @namespace.Constants,
                _ => [],
            };
            return siblings.Any(candidate => !ReferenceEquals(candidate, symbol) &&
                (symbol is FunctionSymbol function && candidate is FunctionSymbol other
                    ? function.ConflictsWithOverloadName(other, newName)
                    : candidate.Name == newName));
        }
        return false;

        IEnumerable<VariableSymbol> ScopeVariables(VariableSymbol variable)
        {
            PositionScope? declarationScope = _semanticInfo.Scopes
                .Where(scope => scope.Variables.Any(candidate => ReferenceEquals(candidate, variable)))
                .OrderBy(scope => scope.Span.Length).FirstOrDefault();
            return declarationScope?.Variables.Where(candidate => !ReferenceEquals(candidate, variable)) ?? [];
        }
    }

    private ImmutableArray<Diagnostic> FilterDiagnostics(TextSpan? span)
    {
        IEnumerable<Diagnostic> diagnostics = Diagnostics;
        if (_primaryTree is not null)
            diagnostics = diagnostics.Where(diagnostic => ReferenceEquals(diagnostic.Location.Source, _primaryTree.Source));
        if (span is { } filter)
            diagnostics = diagnostics.Where(diagnostic => Overlaps(diagnostic.Location.Span, filter));
        return diagnostics.ToImmutableArray();
    }

    private DeclaredTypeSymbol? GetContainingTypeAtPosition(int position)
    {
        if (_primaryTree is null) return null;
        return _semanticInfo.Scopes
            .Where(scope => ReferenceEquals(scope.Source, _primaryTree.Source) && Contains(scope.Span, position, scope.IncludeEnd))
            .OrderBy(scope => scope.Span.Length).Select(scope => scope.Function.ContainingType)
            .FirstOrDefault(type => type is not null) ?? _semanticInfo.TypeRegions
            .Where(region => ReferenceEquals(region.Source, _primaryTree.Source) && Contains(region.Span, position, region.IncludeEnd))
            .OrderBy(region => region.Span.Length).Select(region => region.Type).FirstOrDefault();
    }

    private static IEnumerable<Symbol> AllMembers(DeclaredTypeSymbol type) => type switch
    {
        StructTypeSymbol structure => structure.GetMembers().Concat(structure.BaseType is null ? [] : AllMembers(structure.BaseType)),
        InterfaceTypeSymbol @interface => @interface.SelfAndBaseInterfaces.SelectMany(item => item.GetMembers()),
        _ => type.GetMembers(),
    };

    private static IEnumerable<Symbol> WithoutHiddenMethodOverloads(IEnumerable<Symbol> members)
    {
        // AllMembers visits derived declarations first. Use the same signature
        // comparison as binding, so parameter names do not duplicate overrides.
        var methods = new Dictionary<string, List<FunctionSymbol>>(StringComparer.Ordinal);
        foreach (Symbol member in members)
        {
            if (member is FunctionSymbol { FunctionKind: FunctionKind.Method } method)
            {
                if (!methods.TryGetValue(method.Name, out List<FunctionSymbol>? overloads))
                    methods[method.Name] = overloads = [];
                if (overloads.Any(existing => existing.HasSameSignature(method))) continue;
                overloads.Add(method);
            }
            yield return member;
        }
    }

    private static bool IsUnqualifiedCompletionMember(Symbol member, FunctionSymbol function) => member switch
    {
        ConstantSymbol => true,
        FieldSymbol field => !function.IsStatic || field.IsStatic,
        PropertySymbol property => !function.IsStatic && property.Getter is not null &&
            (!function.IsReadonly || property.Getter.IsReadonly),
        InterfacePropertySymbol property => !function.IsStatic && property.Getter is not null &&
            (!function.IsReadonly || property.Getter.IsReadonly),
        FunctionSymbol method => method.FunctionKind == FunctionKind.Method &&
            (!function.IsStatic || method.IsStatic) &&
            method.ContainingProperty is null && method.ContainingInterfaceProperty is null &&
            method.ContainingIndexer is null && method.ContainingInterfaceIndexer is null &&
            (!function.IsReadonly || method.IsStatic || method.IsReadonly),
        _ => false,
    };

    private static bool IsApplicableMember(Symbol member, MemberLookupOptions options) => member switch
    {
        FieldSymbol field => options.AccessKind == MemberAccessKind.Any ||
            (options.AccessKind == MemberAccessKind.Static) == field.IsStatic,
        FunctionSymbol function => function.FunctionKind == FunctionKind.Method &&
            (options.AccessKind == MemberAccessKind.Any || (options.AccessKind == MemberAccessKind.Static) == function.IsStatic) &&
            (!options.IsReadonlyReceiver || function.IsReadonly),
        ConstantSymbol => options.AccessKind != MemberAccessKind.Instance,
        PropertySymbol property => options.AccessKind != MemberAccessKind.Static &&
            (!options.IsReadonlyReceiver || property.Getter?.IsReadonly == true),
        InterfacePropertySymbol property => options.AccessKind != MemberAccessKind.Static &&
            (!options.IsReadonlyReceiver || property.Getter?.IsReadonly == true),
        SyntheticMemberSymbol synthetic => options.AccessKind != MemberAccessKind.Static &&
            (!options.IsReadonlyReceiver || synthetic.IsReadonly),
        IndexerSymbol indexer => options.AccessKind != MemberAccessKind.Static &&
            (!options.IsReadonlyReceiver || indexer.Getter?.IsReadonly == true),
        InterfaceIndexerSymbol indexer => options.AccessKind != MemberAccessKind.Static &&
            (!options.IsReadonlyReceiver || indexer.Getter?.IsReadonly == true),
        TemplateMethodRequirementSymbol method =>
            (options.AccessKind == MemberAccessKind.Any || (options.AccessKind == MemberAccessKind.Static) == method.IsStatic) &&
            (!options.IsReadonlyReceiver || method.IsReadonly),
        TemplatePropertyRequirementSymbol property =>
            (options.AccessKind == MemberAccessKind.Any || (options.AccessKind == MemberAccessKind.Static) == property.IsStatic) &&
            property.HasGetter && (!options.IsReadonlyReceiver || property.IsReadonly),
        TemplateIndexerRequirementSymbol indexer => options.AccessKind != MemberAccessKind.Static &&
            indexer.HasGetter && (!options.IsReadonlyReceiver || indexer.IsReadonly),
        _ => false,
    };

    private bool IsAccessible(Symbol symbol, DeclaredTypeSymbol? withinType,
        DeclaredTypeSymbol? receiverType = null) => AccessibilityRules.IsAccessible(
            symbol, (Symbol?)withinType ?? GlobalNamespace, receiverType);

    private SourceText GetPrimarySource()
    {
        if (_primaryTree is not null) return _primaryTree.Source;
        if (_syntaxTrees.Length == 1) return _syntaxTrees[0].Source;
        throw new InvalidOperationException("Use Compilation.GetSemanticModel(tree) or LookupSymbols(tree, position) for a multi-file compilation.");
    }

    private PositionScope[] GetScopes(SourceText source, int position)
    {
        PositionScope[] scopes = _semanticInfo.Scopes
            .Where(scope => ReferenceEquals(scope.Source, source) && Contains(scope.Span, position, scope.IncludeEnd))
            .OrderBy(scope => scope.Span.Length).ToArray();
        // Nested blocks share locals; anonymous functions have a separate lexical scope.
        return scopes.FirstOrDefault()?.Function is { } function
            ? scopes.Where(scope => ReferenceEquals(scope.Function, function)).ToArray()
            : scopes;
    }

    private void EnsureTree(SyntaxTree tree)
    {
        if (!_syntaxTrees.Any(candidate => ReferenceEquals(candidate, tree)))
            throw new ArgumentException("The syntax tree does not belong to this compilation.", nameof(tree));
    }

    private static bool Contains(TextSpan span, int position, bool includeEnd = false) =>
        position >= span.Start && (position < span.End || includeEnd && position == span.End);

    private static bool Overlaps(TextSpan left, TextSpan right)
    {
        if (left.Length == 0 && right.Length == 0) return left.Start == right.Start;
        if (left.Length == 0) return left.Start >= right.Start && left.Start < right.End;
        if (right.Length == 0) return right.Start >= left.Start && right.Start < left.End;
        return left.Start < right.End && right.Start < left.End;
    }

    private static ResolvedReferenceKind GetReferenceKind(SyntaxNode syntax) => syntax switch
    {
        TypeSyntax or NewExpressionSyntax or StructPositionalConstructionExpressionSyntax =>
            ResolvedReferenceKind.Type,
        CallExpressionSyntax => ResolvedReferenceKind.Call,
        MemberAccessExpressionSyntax or IndexExpressionSyntax => ResolvedReferenceKind.Member,
        _ => ResolvedReferenceKind.Reference,
    };

    private static bool TryGetReferenceLocation(SyntaxNode syntax, out TextLocation location)
    {
        SyntaxToken? token = syntax switch
        {
            NameExpressionSyntax value => value.IdentifierToken,
            LambdaCaptureSyntax value => value.IdentifierToken,
            MemberAccessExpressionSyntax value => value.MemberToken,
            NamedTypeSyntax value => value.NameToken,
            UnaryTypeSyntax value => value.NameToken,
            NewExpressionSyntax value => value.Type.NameToken,
            StructPositionalConstructionExpressionSyntax value => value.Type.NameToken,
            CallExpressionSyntax value => GetReferenceToken(value.Target),
            BinaryExpressionSyntax value => value.OperatorToken,
            UnaryExpressionSyntax value => value.OperatorToken,
            AssignmentExpressionSyntax value => value.OperatorToken,
            CastExpressionSyntax value => value.CastKeyword,
            AwaitExpressionSyntax value => value.AwaitKeyword,
            LiteralExpressionSyntax value => value.LiteralToken,
            IndexExpressionSyntax value => value.OpenBracketToken,
            ThisExpressionSyntax value => value.ThisKeyword,
            TypeLayoutExpressionSyntax value when value.FieldToken is not null => value.FieldToken,
            _ => null,
        };
        if (token is null)
        {
            location = default;
            return false;
        }
        location = token.Location;
        return true;
    }

    private static SyntaxToken? GetReferenceToken(ExpressionSyntax syntax) => syntax switch
    {
        NameExpressionSyntax value => value.IdentifierToken,
        MemberAccessExpressionSyntax value => value.MemberToken,
        CallExpressionSyntax value => GetReferenceToken(value.Target),
        ParenthesizedExpressionSyntax value => GetReferenceToken(value.Expression),
        _ => null,
    };

    private static bool TryGetDottedName(ExpressionSyntax syntax, out string[] parts)
    {
        var result = new List<string>();
        bool success = Append(syntax);
        parts = success ? result.ToArray() : [];
        return success;

        bool Append(ExpressionSyntax expression)
        {
            switch (expression)
            {
                case NameExpressionSyntax name when !name.IdentifierToken.IsMissing:
                    result.Add(name.IdentifierToken.Text);
                    return true;
                case MemberAccessExpressionSyntax member when member.OperatorToken.Kind == SyntaxKind.DotToken &&
                    !member.MemberToken.IsMissing && Append(member.Receiver):
                    result.Add(member.MemberToken.Text);
                    return true;
                default:
                    return false;
            }
        }
    }

    private static bool TryGetDeclaredType(TypeSymbol type, out DeclaredTypeSymbol declared)
    {
        while (true)
        {
            switch (type)
            {
                case PointerTypeSymbol pointer: type = pointer.ElementType; continue;
                case ReferenceTypeSymbol reference: type = reference.ElementType; continue;
                case ArrayTypeSymbol array: type = array.ElementType; continue;
                case AtomicTypeSymbol atomic: type = atomic.ElementType; continue;
                case OwnershipTypeSymbol ownership: type = ownership.ElementType; continue;
                case LifetimeModifierTypeSymbol modifier: type = modifier.ElementType; continue;
                case DeclaredTypeSymbol result:
                    declared = (DeclaredTypeSymbol)result.GetOriginalDefinition();
                    return true;
                default: declared = null!; return false;
            }
        }
    }

    private static bool IsLifetimeOrOwnershipModifierSyntax(SyntaxNode syntax) => syntax is
        NamedTypeSyntax { NameToken.Kind: SyntaxKind.UniqueKeyword or SyntaxKind.SharedKeyword or
            SyntaxKind.WeakKeyword or SyntaxKind.StorageKeyword or SyntaxKind.PinKeyword or
            SyntaxKind.AtomicKeyword };

    private sealed class ResolvedReferenceIdentityComparer :
        IEqualityComparer<(Symbol Symbol, SourceFileId File, TextSpan Span)>
    {
        public static ResolvedReferenceIdentityComparer Instance { get; } = new();

        public bool Equals((Symbol Symbol, SourceFileId File, TextSpan Span) x,
            (Symbol Symbol, SourceFileId File, TextSpan Span) y) =>
            ReferenceEquals(x.Symbol, y.Symbol) && x.File == y.File && x.Span == y.Span;

        public int GetHashCode((Symbol Symbol, SourceFileId File, TextSpan Span) value) =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(value.Symbol), value.File, value.Span);
    }
}
