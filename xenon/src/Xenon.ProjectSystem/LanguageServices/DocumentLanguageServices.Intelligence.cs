using Xenon.Compiler.Semantics;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;

namespace Xenon.ProjectSystem.LanguageServices;

public sealed partial class DocumentLanguageServices
{
    public async Task<HoverInfo?> GetHoverAsync(int position)
    {
        SemanticModel model = await GetModelAsync().ConfigureAwait(false);
        var occurrence = GetOccurrence(model, position);
        NamedTypeSyntax? annotation = occurrence is null || occurrence.Value.Symbol is DeclaredTypeSymbol or AliasSymbol
            ? GetNodeAtPosition(position, node => node is NamedTypeSyntax named &&
                named.NameToken.Location.Span.Start <= position && position < named.NameToken.Location.Span.End) as NamedTypeSyntax
            : null;
        TypeSymbol? annotatedType = annotation is null ? null : model.GetTypeInfo(annotation, CancellationToken).Type;
        if (occurrence is null)
        {
            SyntaxNode? target = GetNodeAtPosition(position, node => node is NameExpressionSyntax or FreeExpressionSyntax);
            if (target is not null && model.GetSymbolInfo(target, CancellationToken).Intrinsic is { } intrinsic)
            {
                TextSpan span = target is NameExpressionSyntax name ? name.IdentifierToken.Location.Span :
                    ((FreeExpressionSyntax)target).FreeKeyword.Location.Span;
                if (span.Start <= position && position < span.End)
                    return new HoverInfo(string.Join("\n", IntrinsicSignatures(intrinsic).Select(item => item.Display)), null, span);
            }
            if (annotation is not null && annotatedType is not null and not ErrorTypeSymbol)
                return new HoverInfo(annotatedType.ToDisplayString(), annotatedType.Documentation, annotation.NameToken.Location.Span);
            var result = SyntaxNavigator.DescendantNodesAndSelf(Document.SyntaxTree.Root)
                .OfType<ExpressionSyntax>()
                .Where(expression => expression is LiteralExpressionSyntax or LockExpressionSyntax or MoveExpressionSyntax
                    or UnaryExpressionSyntax or PostfixUnaryExpressionSyntax or BinaryExpressionSyntax or AssignmentExpressionSyntax
                    or SwapExpressionSyntax or CompareExchangeExpressionSyntax or CastExpressionSyntax or TypeLayoutExpressionSyntax
                    or NewExpressionSyntax)
                .Select(expression => (Expression: expression, Token: expression is CompareExchangeExpressionSyntax exchange &&
                    position >= exchange.ArrowToken.Location.Span.Start ? exchange.ArrowToken : SyntaxNavigator.GetExpressionToken(expression)))
                .Where(item => item.Token.Location.Span.Start <= position &&
                    (position < item.Token.Location.Span.End || position == item.Token.Location.Span.End &&
                        item.Expression is LiteralExpressionSyntax or LockExpressionSyntax))
                .OrderByDescending(item => item.Token.Location.Span.Start).FirstOrDefault();
            if (result.Expression is null) return null;
            TypeSymbol type = model.GetTypeInfo(result.Expression, CancellationToken).Type;
            return type is ErrorTypeSymbol ? null : new HoverInfo(type.ToDisplayString(), null, result.Token.Location.Span);
        }
        Symbol symbol = UnwrapAlias(occurrence.Value.Symbol);
        string display = HoverDisplay(symbol);
        if (symbol is DeclaredTypeSymbol && annotatedType is DeclaredTypeSymbol concrete &&
            !ReferenceEquals(symbol, concrete) && ReferenceEquals(concrete.GetOriginalDefinition(), symbol))
            display += "\n" + concrete.ToDisplayString();
        return new HoverInfo(display, symbol.Documentation, occurrence.Value.Span);
    }

    public async Task<CompletionCandidate[]> GetCompletionsAsync(int position, string? triggerCharacter = null)
    {
        CheckPosition(position);
        if (triggerCharacter == ">" &&
            (position < 2 || Document.EffectiveText[position - 2] != '-' ||
             Document.EffectiveText[position - 1] != '>'))
            return [];
        var tree = Document.SyntaxTree;
        if (tree.IsCompletionSuppressed(position)) return [];
        MemberAccessExpressionSyntax? access = SyntaxNavigator.DescendantNodesAndSelf(Document.SyntaxTree.Root)
            .OfType<MemberAccessExpressionSyntax>()
            .Where(candidate => candidate.OperatorToken.Location.Span.End <= position &&
                position <= Math.Max(candidate.MemberToken.Location.Span.End, candidate.OperatorToken.Location.Span.End + 1))
            .OrderByDescending(candidate => candidate.OperatorToken.Location.Span.Start).FirstOrDefault();
        UsingDirectiveSyntax? import = Document.SyntaxTree.Root.Usings.FirstOrDefault(item =>
            (item.EqualsToken ?? item.UsingKeyword).Location.Span.End <= position &&
            position <= item.SemicolonToken.Location.Span.Start);
        NewExpressionSyntax? allocation = access is null ? SyntaxNavigator.DescendantNodesAndSelf(Document.SyntaxTree.Root)
            .OfType<NewExpressionSyntax>().FirstOrDefault(node =>
                (node.Allocator is null ? node.NewKeyword.Location.Span.End : SyntaxNavigator.GetSpan(node.Allocator).End + 1) <= position &&
                position <= Math.Min(SyntaxNavigator.GetSpan(node.Type).End, node.OpenDelimiterToken.Location.Span.Start)) : null;
        var name = allocation is null ? null : SyntaxNavigator.DescendantNodesAndSelf(allocation.Type)
            .OfType<NamedTypeSyntax>().Where(type => position <= type.NameToken.Location.Span.End &&
                (ReferenceEquals(type, allocation.Type) || position >= type.NameParts[0].Location.Span.Start))
            .OrderBy(type => SyntaxNavigator.GetSpan(type).Length).FirstOrDefault();
        int depth = name?.DotTokens.Count(dot => dot.Location.Span.End <= position) ?? 0;
        SyntaxCompletionContext? context = access is null && import is null && depth == 0
            ? tree.GetCompletionContext(position, CancellationToken) : null;
        if (context is { KeywordsOnly: true } targets)
            return targets.Keywords.Select(word => new CompletionCandidate(word, null, KeywordCompletionDetail(word), null)).ToArray();
        SemanticModel model = await GetModelAsync().ConfigureAwait(false);
        IEnumerable<Symbol> symbols = import is not null
            ? model.GetUsingCompletionSymbols(Document.SyntaxTree, import, position, CancellationToken)
            : depth > 0 ? model.GetQualifiedTypeCompletions(Document.SyntaxTree,
                name!.NameParts.Take(depth).Select(part => part.Text).ToArray(), CancellationToken)
            : access is null ? model.GetCompletionSymbols(Document.SyntaxTree, position, CancellationToken)
            : model.GetCompletionSymbols(access, position, CancellationToken);
        bool scalarAllocation = allocation is { IsArrayAllocation: false, OpenDelimiterToken.IsMissing: false } &&
            ReferenceEquals(name, allocation.Type);
        if (allocation is not null)
            symbols = symbols.Where(symbol => UnwrapAlias(symbol) is NamespaceSymbol ||
                UnwrapAlias(symbol) is TypeSymbol type && model.IsAccessibleAt(type, Document.SyntaxTree, position) &&
                type is not StructTypeSymbol { IsStatic: true } &&
                (!scalarAllocation || type is GenericParameterSymbol or StructTypeSymbol { IsAbstract: false }));
        var receiver = access is null ? default : model.GetCompletionReceiver(access.Receiver, CancellationToken);
        bool instanceCompletion = receiver.Kind == CompletionReceiverKind.Value;
        var visible = symbols.ToArray();
        var items = visible.Where(EditorSymbolClassifier.IsEditorVisible).Where(symbol => symbol.Kind != SymbolKind.Error)
            .Where(symbol => symbol is not FunctionSymbol { AllocationOperation: not AllocationOperation.None })
            .DistinctBy(symbol => (symbol.Name, EditorSymbolClassifier.GetKind(symbol),
                symbol.ToDisplayString(SymbolDisplayFormat.Signature)))
            .Select(symbol => new CompletionCandidate(symbol.Name,
                instanceCompletion && symbol is FunctionSymbol { IsExtension: true }
                    ? EditorSymbolKind.Method : EditorSymbolClassifier.GetKind(symbol),
                SymbolDisplay.CallSignature(symbol, instanceCompletion, receiver.Type as GenericParameterSymbol), symbol.Documentation)).ToList();
        if (context is { Keywords: var keywords })
        {
            if (allocation is null && keywords.Contains("new"))
                foreach (var op in model.GetTaskCompletionOperators(Document.SyntaxTree, position, visible, CancellationToken))
                    items.Add(new CompletionCandidate(OperatorFacts.GetSpelling(op.OperatorKind!.Value), EditorSymbolKind.Function,
                        op.ToDisplayString(SymbolDisplayFormat.Signature), op.Documentation));
            items.AddRange(keywords.Where(keyword => allocation is null ||
                keyword != "void" && (SyntaxFacts.IsPrimitiveTypeKeyword(SyntaxFacts.GetKeywordKind(keyword)) ||
                keyword == "storage" || !scalarAllocation && SyntaxFacts.IsTypeName(SyntaxFacts.GetKeywordKind(keyword)))).Select(keyword =>
                new CompletionCandidate(keyword, null, KeywordCompletionDetail(keyword), null)));
        }
        return items.ToArray();
    }

    public async Task<SignatureResult?> GetSignatureHelpAsync(int position)
    {
        CheckPosition(position);
        SemanticModel model = await GetModelAsync().ConfigureAwait(false);
        SyntaxNode? call = SyntaxNavigator.DescendantNodesAndSelf(Document.SyntaxTree.Root)
            .Where(node => node is CallExpressionSyntax or NewExpressionSyntax or IndexExpressionSyntax or FreeExpressionSyntax or TypeLayoutExpressionSyntax or
                CastExpressionSyntax or StructPositionalConstructionExpressionSyntax or
                ConstructorDeclarationSyntax { BaseKeyword: not null, BaseOpenParenthesisToken: not null })
            .Where(node => CallStart(node) <= position && position <= CallEnd(node) ||
                node is NewExpressionSyntax allocation && InProviderArguments(allocation, position))
            .OrderBy(node => SyntaxNavigator.GetSpan(node).Length).FirstOrDefault();
        if (call is null) return null;
        if (call is StructPositionalConstructionExpressionSyntax aggregate)
        {
            if (model.GetTypeInfo(aggregate.Type, CancellationToken).Type is not StructTypeSymbol structure)
                return null;
            var fields = structure.AllInstanceFields;
            var writablePrefix = fields.TakeWhile(field => !field.IsAllocatorField &&
                model.IsAccessibleAt(field, Document.SyntaxTree, position, structure)).ToArray();
            if (writablePrefix.Length == 0 || fields.Skip(writablePrefix.Length)
                .Any(field => field.Initializer is null && !field.IsAllocatorField)) return null;
            var slots = writablePrefix.Select(field => new SignatureParameter(field.Name,
                field.ToDisplayString(SymbolDisplayFormat.Signature), field.Documentation.Summary)).ToArray();
            int activeSlot = aggregate.CommaTokens.Count(comma => comma.Location.Span.Start < position);
            if (activeSlot >= slots.Length) return null;
            var signature = new SignatureCandidate(structure,
                structure.ToDisplayString() + " { " + string.Join(", ", slots.Select(slot => slot.Display)) + " }", slots);
            return new SignatureResult([signature], 0, activeSlot);
        }
        if (call is TypeLayoutExpressionSyntax layout)
            return new SignatureResult([LayoutSignature(layout)], 0,
                layout.CommaToken is { } comma && comma.Location.Span.Start < position ? 1 : 0);
        SymbolInfo info;
        bool memberCall = false;
        TypeSymbol? receiverType = null;
        IEnumerable<Symbol?> available;
        if (call is NewExpressionSyntax { Allocator: { } provider } allocationCall && InProviderArguments(allocationCall, position))
        {
            if (model.GetTypeInfo(allocationCall.Type, CancellationToken).Type is not StructTypeSymbol allocatedType) return null;
            var providerType = model.GetTypeInfo(provider, CancellationToken).Type;
            var contextOwner = allocatedType;
            while (contextOwner.AllocationConstructors.IsEmpty && contextOwner.BaseType is { } parent) contextOwner = parent;
            var selected = AllocationRules.SelectConstructor(contextOwner, providerType);
            if (selected is null || !model.IsAccessibleAt(selected, Document.SyntaxTree, position, contextOwner)) return null;
            info = SymbolInfo.FromSymbol(selected);
            available = contextOwner.AllocationConstructors.Where(candidate => candidate.Parameters.Length == 1);
            receiverType = contextOwner;
        }
        else if (call is ConstructorDeclarationSyntax initializer)
        {
            info = model.GetSymbolInfoAtPosition(Document.SyntaxTree,
                initializer.BaseKeyword!.Location.Span.Start, CancellationToken);
            available = model.GetConstructorInitializerCandidates(initializer, CancellationToken)
                .OrderByDescending(candidate => ReferenceEquals(candidate, info.Symbol));
        }
        else
        {
            info = model.GetSymbolInfo(call, CancellationToken);
            if (info.Intrinsic is { } intrinsic)
            {
                SignatureCandidate[] overloads = IntrinsicSignatures(intrinsic);
                int argument = Commas(call).Count(token => token.Location.Span.Start < position);
                int arity = call is CallExpressionSyntax invocationSyntax
                    ? Math.Max(invocationSyntax.Arguments.Length, invocationSyntax.CommaTokens.Length + 1) : 1;
                int overload = Array.FindIndex(overloads, item => item.Parameters.Length >= arity);
                if (overload < 0) overload = overloads.Length - 1;
                return new SignatureResult(overloads, overload, Math.Min(argument, overloads[overload].Parameters.Length - 1));
            }
            if (call is CallExpressionSyntax invocation)
            {
                SymbolInfo target = model.GetSymbolInfo(invocation.Target, CancellationToken);
                if (info.IndirectCallableType is null && info.Symbol is null && info.CandidateSymbols.IsEmpty &&
                    invocation.Target is MemberAccessExpressionSyntax or NameExpressionSyntax) info = target;
                if (invocation.Target is MemberAccessExpressionSyntax access)
                {
                    var receiver = model.GetCompletionReceiver(access.Receiver, CancellationToken);
                    receiverType = receiver.Type;
                    memberCall = receiver.Kind == CompletionReceiverKind.Value;
                }
            }
            else if (call is IndexExpressionSyntax index) receiverType = model.GetCompletionReceiver(index.Receiver, CancellationToken).Type;
            else if (call is NewExpressionSyntax creation) receiverType = model.GetTypeInfo(creation.Type, CancellationToken).Type;
            if (info.CandidateReason == CandidateReason.Inaccessible) return null;
            available = info.IndirectCallableType is null ? new[] { info.Symbol }.Concat(info.CandidateSymbols) : [];
        }
        var seenCandidates = new HashSet<Symbol>(ReferenceEqualityComparer.Instance);
        Symbol[] candidates = available.OfType<Symbol>()
            .Where(EditorSymbolClassifier.IsEditorVisible)
            .Where(symbol => model.IsAccessibleAt(symbol, Document.SyntaxTree, position, receiverType))
            .Where(symbol => symbol is FunctionSymbol or IndexerSymbol or InterfaceIndexerSymbol or
                TemplateMethodRequirementSymbol or TemplateConstructorRequirementSymbol or TemplateIndexerRequirementSymbol or
                SyntheticMemberSymbol { MemberKind: SyntheticMemberKind.Method })
            .Where(symbol => seenCandidates.Add(symbol.GetOriginalDefinition())).ToArray();
        int activeParameter = Commas(call).Count(token => token.Location.Span.Start < position);
        if (candidates.Length == 0)
        {
            if (call is not CallExpressionSyntax indirect) return null;
            TypeSymbol type = info.IndirectCallableType ?? model.GetTypeInfo(indirect.Target, CancellationToken).Type;
            if (type is ErrorTypeSymbol && model.GetSymbolInfo(indirect.Target, CancellationToken).Symbol is { } target)
                type = SemanticModel.GetAssociatedType(target) ?? type;
            var parameterTypes = type switch
            {
                FunctionValueTypeSymbol value => value.ParameterTypes,
                FunctionPointerTypeSymbol pointer => pointer.ParameterTypes,
                _ => default,
            };
            if (parameterTypes.IsDefault) return null;
            var parameters = parameterTypes.Select(item => new SignatureParameter(null, item.ToDisplayString(), null)).ToArray();
            return new SignatureResult([new SignatureCandidate(type, type.ToDisplayString(), parameters)], 0,
                Math.Clamp(activeParameter, 0, Math.Max(0, parameters.Length - 1)));
        }
        var signatures = candidates.Select(candidate =>
        {
            bool receiverSupplied = memberCall && candidate is FunctionSymbol { IsExtension: true };
            var parameters = Parameters(candidate).Skip(receiverSupplied ? 1 : 0).Select(parameter => new SignatureParameter(
                parameter.Name, SymbolDisplay.ParameterDisplay(parameter, receiverType as GenericParameterSymbol),
                candidate.Documentation.Parameters.GetValueOrDefault(parameter.Name) ?? parameter.Documentation.Summary)).ToArray();
            return new SignatureCandidate(candidate, SymbolDisplay.CallSignature(candidate, receiverSupplied,
                receiverType as GenericParameterSymbol), parameters);
        }).ToArray();
        int activeSignature = info.Symbol is null ? 0 : Array.FindIndex(candidates,
            candidate => ReferenceEquals(candidate, info.Symbol));
        if (info.Symbol is null || activeSignature < 0)
        {
            activeSignature = Array.FindIndex(signatures, signature => signature.Parameters.Length > activeParameter);
            if (activeSignature < 0) activeSignature = 0;
        }
        int maxParameter = signatures[activeSignature].Parameters.Length;
        return new SignatureResult(signatures, activeSignature,
            maxParameter == 0 ? 0 : Math.Min(activeParameter, maxParameter - 1));
    }

    private static string KeywordCompletionDetail(string keyword)
    {
        if (SyntaxFacts.IsPrimitiveTypeKeyword(SyntaxFacts.GetKeywordKind(keyword)))
            return "primitive type";
        return keyword switch
        {
            "var" => "local variable type inference",
            "allocator" => "allocator declaration",
            "unique" or "shared" or "weak" or "storage" or "pin" or "atomic" or "function" =>
                "type-forming keyword",
            "new" or "move" or "lock" or "await" => "value-forming keyword",
            "async" => "function completion modifier",
            "resolve" or "reject" => "completion operator",
            "malloc" or "calloc" or "free" or "delete" or "destruct" => "lifetime operation keyword",
            "true" or "false" or "null" => "literal keyword",
            _ => "keyword",
        };
    }

    private static SignatureCandidate[] IntrinsicSignatures(IntrinsicCallInfo intrinsic) =>
        intrinsic.GetSignatures().Select(form =>
        {
            var parameters = form.Parameters.Select(arg => new SignatureParameter(arg.Name, $"{arg.TypeDisplay} {arg.Name}", null)).ToArray();
            return new SignatureCandidate(null, $"{form.ReturnType} {intrinsic.Name}({string.Join(", ", parameters.Select(p => p.Display))})", parameters);
        }).ToArray();

    private static SignatureCandidate LayoutSignature(TypeLayoutExpressionSyntax layout)
    {
        SignatureParameter[] operands = layout.Keyword.Kind == SyntaxKind.OffsetOfKeyword
            ? [new("type", "type", null), new("field", "field", null)]
            : [new("type", "type", null)];
        return new SignatureCandidate(null,
            $"{BuiltinTypes.NUInt.ToDisplayString()} {layout.Keyword.Text}({string.Join(", ", operands.Select(p => p.Display))})", operands);
    }
    private static string HoverDisplay(Symbol symbol)
    {
        string display = symbol.ToDisplayString(SymbolDisplayFormat.Declaration);
        if (symbol is StructTypeSymbol structure)
        {
            var bases = new[] { structure.BaseType?.ToDisplayString(TypeDisplayFormat.FullyQualified) }
                .OfType<string>().Concat(structure.Interfaces.Select(item =>
                    item.ToDisplayString(TypeDisplayFormat.FullyQualified))).ToArray();
            if (bases.Length > 0) display += " : " + string.Join(", ", bases);
        }
        else if (symbol is InterfaceTypeSymbol @interface && !@interface.BaseInterfaces.IsEmpty)
            display += " : " + string.Join(", ", @interface.BaseInterfaces.Select(item =>
                item.ToDisplayString(TypeDisplayFormat.FullyQualified)));
        else if (symbol is ConstantSymbol { HasValue: true } constant)
            display += $" = {constant.Value ?? "null"}";
        else if (symbol is FieldSymbol { ConstantValue: not null } field)
            display += $" = {field.ConstantValue}";
        return display;
    }
    private static IEnumerable<ParameterSymbol> Parameters(Symbol symbol) => symbol switch
    {
        FunctionSymbol function => function.Parameters,
        IndexerSymbol indexer => indexer.Parameters,
        InterfaceIndexerSymbol indexer => indexer.Parameters,
        SyntheticMemberSymbol member => member.Parameters,
        TemplateMethodRequirementSymbol method => method.Parameters,
        TemplateConstructorRequirementSymbol constructor => constructor.Parameters,
        TemplateIndexerRequirementSymbol requirement => requirement.Parameters,
        _ => [],
    };

    private static IEnumerable<SyntaxToken> Commas(SyntaxNode node) => node switch
    {
        CallExpressionSyntax call => call.CommaTokens,
        NewExpressionSyntax creation => creation.CommaTokens,
        IndexExpressionSyntax index => index.CommaTokens,
        ConstructorDeclarationSyntax constructor => constructor.BaseCommaTokens,
        _ => [],
    };

    private static int CallStart(SyntaxNode node) => node switch
    {
        CallExpressionSyntax call => call.OpenParenthesisToken.Location.Span.End,
        CastExpressionSyntax cast => cast.OpenParenthesisToken.Location.Span.End,
        StructPositionalConstructionExpressionSyntax aggregate => aggregate.OpenBraceToken.Location.Span.End,
        NewExpressionSyntax creation => creation.OpenDelimiterToken.Location.Span.End,
        IndexExpressionSyntax index => index.OpenBracketToken.Location.Span.End,
        FreeExpressionSyntax free => free.OpenParenthesisToken.Location.Span.End,
        TypeLayoutExpressionSyntax layout => layout.OpenParenthesisToken.Location.Span.End,
        ConstructorDeclarationSyntax { BaseOpenParenthesisToken: { } open } => open.Location.Span.End,
        _ => int.MaxValue,
    };

    private static int CallEnd(SyntaxNode node) => node switch
    {
        CallExpressionSyntax call => call.CloseParenthesisToken.Location.Span.Start,
        CastExpressionSyntax cast => cast.CloseParenthesisToken.Location.Span.Start,
        StructPositionalConstructionExpressionSyntax aggregate => aggregate.CloseBraceToken.Location.Span.Start,
        NewExpressionSyntax creation => creation.CloseDelimiterToken.Location.Span.Start,
        IndexExpressionSyntax index => index.CloseBracketToken.Location.Span.Start,
        FreeExpressionSyntax free => free.CloseParenthesisToken.Location.Span.Start,
        TypeLayoutExpressionSyntax layout => layout.CloseParenthesisToken.Location.Span.Start,
        ConstructorDeclarationSyntax { BaseCloseParenthesisToken: { } close } =>
            close.Location.Span.Start,
        _ => -1,
    };

    private static bool InProviderArguments(NewExpressionSyntax allocation, int position) =>
        allocation.AllocatorOpenParenthesis is { } open && allocation.AllocatorCloseParenthesis is { } close &&
        open.Location.Span.End <= position && position <= close.Location.Span.Start;
}
