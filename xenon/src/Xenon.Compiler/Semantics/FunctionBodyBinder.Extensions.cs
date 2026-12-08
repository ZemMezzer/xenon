using System.Collections.Immutable;
using Xenon.Compiler.Diagnostics;
using Xenon.Compiler.Semantics.Binding;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;

namespace Xenon.Compiler.Semantics;

internal sealed partial class FunctionBodyBinder
{
    private sealed record ExtensionLookup(CallExpressionSyntax DirectCall, FunctionSymbol[] Local,
        FunctionSymbol[] Imported, FunctionSymbol[] Inaccessible);

    internal static IEnumerable<FunctionSymbol> GetExtensionCompletions(FileSymbolScope scope, Symbol context,
        BoundExpression receiver, CancellationToken cancellationToken)
    {
        GenericStructSpecializer? speculative = null;
        var constraints = new GenericConstraintValidator();
        foreach (var ns in scope.ImportedNamespaces.Prepend(scope.ContainingNamespace).Distinct())
        foreach (var function in ns.Extensions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!AccessibilityRules.IsAccessible(function, context)) continue;
            TypeSymbol parameter = function.Parameters[0].Type;
            if (ContainsGenericParameter(parameter))
            {
                var inferred = new Dictionary<GenericParameterSymbol, TypeSymbol>();
                if (!TryInferGenericType(scope.TypeFactory, parameter, receiver.Type, inferred)) continue;
                TypeSymbol Substitute(TypeSymbol type)
                {
                    if (type is GenericParameterSymbol p) return inferred.GetValueOrDefault(p, p);
                    if (!ContainsGenericParameter(type)) return type;
                    speculative ??= scope.GenericStructSpecializer?.CreateSpeculative(new DiagnosticBag());
                    return speculative?.Substitute(type, inferred) ?? type;
                }
                if (inferred.Any(pair => pair.Value is GenericParameterSymbol open
                        ? pair.Key.Constraints.Any(required => !GenericConstraintGuarantees.IsGuaranteed(open, required, Substitute))
                        : !constraints.Validate(pair.Key, pair.Value, Substitute).IsValid)) continue;
                // Successful structural inference already matched the receiver. A reference
                // parameter additionally needs the usual reference binding check.
                parameter = parameter is ReferenceTypeSymbol reference
                    ? scope.TypeFactory.ReferenceTo(receiver.Type is ReferenceTypeSymbol r ? r.ElementType : receiver.Type, reference.IsReadonly)
                    : receiver.Type;
            }
            if (GetStandardArgumentConversionCost(parameter, receiver) is not null ||
                HasContextualOwnershipConversion(parameter, receiver) ||
                FindUserConversions(receiver, parameter, explicitContext: false, context).Length != 0)
                yield return function;
        }
    }

    private ExtensionLookup? LookupExtensions(CallExpressionSyntax call)
    {
        if (call.Target is not MemberAccessExpressionSyntax { OperatorToken.Kind: SyntaxKind.DotToken } member)
            return null;
        string name = member.MemberToken.Text;
        var local = _fileScope.ContainingNamespace.FindExtensions(name);
        List<FunctionSymbol>? imported = null;
        foreach (NamespaceSymbol ns in _fileScope.ImportedNamespaces)
        {
            if (ns == _fileScope.ContainingNamespace || ns.FindExtensions(name) is not { Count: > 0 } found) continue;
            (imported ??= []).AddRange(found);
        }
        if (local.Count == 0 && imported is null) return null;

        // Type and namespace qualification keep their existing meaning.
        if (TryResolveStaticTypeReceiver(member, out _) ||
            TryGetDottedName(member.Receiver, out var parts) && !HasValueSymbol(parts[0].Text, parts[0].Location) &&
            _fileScope.ResolveNamespacePath(parts.Select(token => token.Text).ToArray()) is not null)
            return null;

        imported ??= [];
        return new ExtensionLookup(call with { Arguments = call.Arguments.Insert(0, member.Receiver) },
            local.Where(IsAccessible).ToArray(), imported.Where(IsAccessible).ToArray(),
            local.Concat(imported).Where(function => !IsAccessible(function)).ToArray());
    }

    private static bool CanTryNextScope(CandidateReason reason) =>
        reason is CandidateReason.NotFound or CandidateReason.WrongArity or CandidateReason.NotInvocable;

    private BoundExpression BindExtensionCall(ExtensionLookup lookup, ImmutableArray<BoundExpression> arguments,
        MemberAccessExpressionSyntax member)
    {
        var location = member.MemberToken.Location;
        var call = lookup.DirectCall;
        ImmutableArray<TypeSymbol> explicitTypes = default;
        if (call.TypeArguments is { } typeArguments)
        {
            _ = GetTransactionalGenericSpecializer(arguments, out FileSymbolScope resolutionScope);
            explicitTypes = typeArguments.Arguments.Select(type =>
                TypeResolver.Resolve(type, resolutionScope, _diagnostics)).ToImmutableArray();
            foreach (var transaction in GetDeferredArgumentTransactions(arguments, reverse: false))
                transaction.RecordGeneratedArtifactRollback(() => _semanticInfo.RollbackSyntax(typeArguments));
        }

        int? completed = call.CloseParenthesisToken.IsMissing ? GetCompletedArgumentCount(call.Arguments, true) : null;
        foreach (var candidates in new[] { lookup.Local, lookup.Imported })
        {
            if (candidates.Length == 0) continue;
            FunctionSymbol? function = ResolveCallableOverload(candidates, arguments, location,
                $"extension '{member.MemberToken.Text}'", member, out CandidateReason reason,
                completedArgumentCount: completed, allowNoMatch: true, explicitTypes: explicitTypes);
            if (function is not null) return BindSelectedExtension(function);
            if (reason is CandidateReason.Ambiguous or CandidateReason.Incomplete) return new BoundErrorExpression();
        }

        // With a single declaration the ordinary binder can diagnose the specific
        // argument, missing type argument, or failed constraint at its source span.
        var visible = lookup.Local.Concat(lookup.Imported).ToArray();
        if (visible.Length == 1 && !completed.HasValue && lookup.Inaccessible.Length == 0)
        {
            FunctionSymbol candidate = visible[0];
            if (explicitTypes.IsDefault || candidate.TypeParameters.Length == explicitTypes.Length)
            {
                if (candidate.TypeParameters.IsEmpty || !explicitTypes.IsDefault && !explicitTypes.Any(ContainsGenericParameter))
                    return BindSelectedExtension(candidate);
                // Inferred and open calls failed the shared constraint/conversion probe.
                // Keep its decision, including when another argument is still generic.
                ResolveCallableOverload(visible, arguments, location, $"extension '{member.MemberToken.Text}'",
                    member, out _, explicitTypes: explicitTypes);
                return new BoundErrorExpression();
            }
            _diagnostics.Report(location,
                $"'{candidate.FullName}' expects {candidate.TypeParameters.Length} type argument(s)",
                DiagnosticIds.GenericArityMismatch);
            RollbackUnmaterializedContextualArguments(arguments);
            return new BoundErrorExpression();
        }

        bool inaccessible = lookup.Inaccessible.Any(candidate => ResolveCallableOverload([candidate], arguments,
            location, $"extension '{member.MemberToken.Text}'", member, out _, completedArgumentCount: completed,
            allowNoMatch: true, explicitTypes: explicitTypes) is not null);
        var remaining = inaccessible || visible.Length == 0 ? lookup.Inaccessible : visible;
        RecordCandidates(member, null, remaining, inaccessible ? CandidateReason.Inaccessible : CandidateReason.NotInvocable);
        if (!completed.HasValue)
            _diagnostics.Report(location, inaccessible
                ? $"extension '{member.MemberToken.Text}' is inaccessible: {FormatExtensionCandidates(remaining)}"
                : $"no applicable extension '{member.MemberToken.Text}' for these arguments; candidates: {FormatExtensionCandidates(remaining)}",
                inaccessible ? DiagnosticIds.InaccessibleSymbol : DiagnosticIds.NoMatchingCandidate);
        RollbackUnmaterializedContextualArguments(arguments);
        return new BoundErrorExpression();

        BoundExpression BindSelectedExtension(FunctionSymbol function)
        {
            BoundExpression result = BindSelectedFunction(call, function, arguments, location, explicitTypes);
            if (_semanticInfo.Symbols.TryGetValue(member, out var info) && info.Symbol is not null)
                _semanticInfo.Symbols[member] = info with { IsExtensionCall = true };
            return result;
        }
    }

    private static string FormatExtensionCandidates(IEnumerable<FunctionSymbol> candidates) =>
        string.Join(", ", candidates.Select(candidate => candidate.ToDisplayString(SymbolDisplayFormat.QualifiedSignature))
            .Order(StringComparer.Ordinal));
}
