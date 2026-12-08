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
        if (occurrence is null)
        {
            LiteralExpressionSyntax? literal = SyntaxNavigator.DescendantNodesAndSelf(Document.SyntaxTree.Root)
                .OfType<LiteralExpressionSyntax>()
                .Where(candidate => candidate.LiteralToken.Kind == SyntaxKind.CharacterLiteralToken &&
                    position >= candidate.LiteralToken.Location.Span.Start &&
                    position <= candidate.LiteralToken.Location.Span.End)
                .OrderBy(candidate => candidate.LiteralToken.Location.Span.Length).FirstOrDefault();
            if (literal is not null)
            {
                TypeSymbol literalType = model.GetTypeInfo(literal, CancellationToken).Type;
                if (literalType is not ErrorTypeSymbol)
                    return new HoverInfo(literalType.ToDisplayString(), null, literal.LiteralToken.Location.Span);
            }
            LockExpressionSyntax? @lock = SyntaxNavigator.DescendantNodesAndSelf(Document.SyntaxTree.Root)
                .OfType<LockExpressionSyntax>()
                .Where(candidate => position >= candidate.LockKeyword.Location.Span.Start &&
                    position <= candidate.LockKeyword.Location.Span.End)
                .OrderBy(candidate => SyntaxNavigator.GetSpan(candidate).Length).FirstOrDefault();
            if (@lock is null) return null;
            TypeSymbol type = model.GetTypeInfo(@lock, CancellationToken).Type;
            if (type is ErrorTypeSymbol) return null;
            return new HoverInfo(type.ToDisplayString(), null, @lock.LockKeyword.Location.Span);
        }
        Symbol symbol = UnwrapAlias(occurrence.Value.Symbol);
        return new HoverInfo(HoverDisplay(symbol), symbol.Documentation, occurrence.Value.Span);
    }

    public async Task<CompletionCandidate[]> GetCompletionsAsync(int position, string? triggerCharacter = null)
    {
        CheckPosition(position);
        SemanticModel model = await GetModelAsync().ConfigureAwait(false);
        if (triggerCharacter == ">" &&
            (position < 2 || Document.EffectiveText[position - 2] != '-' ||
             Document.EffectiveText[position - 1] != '>'))
            return [];
        MemberAccessExpressionSyntax? access = SyntaxNavigator.DescendantNodesAndSelf(Document.SyntaxTree.Root)
            .OfType<MemberAccessExpressionSyntax>()
            .Where(candidate => candidate.OperatorToken.Location.Span.End <= position &&
                position <= Math.Max(candidate.MemberToken.Location.Span.End, candidate.OperatorToken.Location.Span.End + 1))
            .OrderByDescending(candidate => candidate.OperatorToken.Location.Span.Start).FirstOrDefault();
        IEnumerable<Symbol> symbols = access is null
            ? model.GetCompletionSymbols(Document.SyntaxTree, position, CancellationToken)
            : model.GetCompletionSymbols(access, position, CancellationToken);
        bool instanceCompletion = access is not null && model.GetCompletionReceiver(access.Receiver, CancellationToken).Kind == CompletionReceiverKind.Value;
        var items = symbols.Where(EditorSymbolClassifier.IsEditorVisible).Where(symbol => symbol.Kind != SymbolKind.Error)
            .Where(symbol => symbol is not FunctionSymbol { AllocationOperation: not AllocationOperation.None })
            .DistinctBy(symbol => (symbol.Name, EditorSymbolClassifier.GetKind(symbol),
                symbol.ToDisplayString(SymbolDisplayFormat.Signature)))
            .Select(symbol => new CompletionCandidate(symbol.Name,
                instanceCompletion && symbol is FunctionSymbol { IsExtension: true }
                    ? EditorSymbolKind.Method : EditorSymbolClassifier.GetKind(symbol),
                symbol.ToDisplayString(SymbolDisplayFormat.Signature), symbol.Documentation)).ToList();
        if (access is null)
            items.AddRange(SyntaxFacts.GetEditorKeywordTexts().Select(keyword =>
                new CompletionCandidate(keyword, null, KeywordCompletionDetail(keyword), null)));
        return items.ToArray();
    }

    public async Task<SignatureResult?> GetSignatureHelpAsync(int position)
    {
        CheckPosition(position);
        SemanticModel model = await GetModelAsync().ConfigureAwait(false);
        SyntaxNode? call = SyntaxNavigator.DescendantNodesAndSelf(Document.SyntaxTree.Root)
            .Where(node => node is CallExpressionSyntax or NewExpressionSyntax or IndexExpressionSyntax or
                ConstructorDeclarationSyntax { BaseKeyword: not null, BaseOpenParenthesisToken: not null })
            .Where(node => CallStart(node) <= position && position <= CallEnd(node))
            .OrderBy(node => SyntaxNavigator.GetSpan(node).Length).FirstOrDefault();
        if (call is null) return null;
        SymbolInfo info;
        IEnumerable<Symbol?> available;
        if (call is ConstructorDeclarationSyntax initializer)
        {
            info = model.GetSymbolInfoAtPosition(Document.SyntaxTree,
                initializer.BaseKeyword!.Location.Span.Start, CancellationToken);
            available = model.GetConstructorInitializerCandidates(initializer, CancellationToken)
                .OrderByDescending(candidate => ReferenceEquals(candidate, info.Symbol));
        }
        else
        {
            info = model.GetSymbolInfo(call, CancellationToken);
            available = new[] { info.Symbol }.Concat(info.CandidateSymbols);
        }
        var seenCandidates = new HashSet<Symbol>(ReferenceEqualityComparer.Instance);
        Symbol[] candidates = available.OfType<Symbol>()
            .Where(EditorSymbolClassifier.IsEditorVisible)
            .Where(symbol => symbol is FunctionSymbol or IndexerSymbol or InterfaceIndexerSymbol or
                SyntheticMemberSymbol { MemberKind: SyntheticMemberKind.Method })
            .Where(seenCandidates.Add).ToArray();
        if (candidates.Length == 0) return null;
        int activeParameter = Commas(call).Count(token => token.Location.Span.Start < position);
        var signatures = candidates.Select(candidate =>
            new SignatureCandidate(candidate, Parameters(candidate).ToArray())).ToArray();
        int maxParameter = signatures.Max(signature => signature.Parameters.Length);
        int activeSignature = info.Symbol is null ? 0 : Array.FindIndex(candidates,
            candidate => ReferenceEquals(candidate, info.Symbol));
        if (activeSignature < 0) activeSignature = 0;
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
        NewExpressionSyntax creation => creation.OpenDelimiterToken.Location.Span.End,
        IndexExpressionSyntax index => index.OpenBracketToken.Location.Span.End,
        ConstructorDeclarationSyntax { BaseOpenParenthesisToken: { } open } => open.Location.Span.End,
        _ => int.MaxValue,
    };

    private static int CallEnd(SyntaxNode node) => node switch
    {
        CallExpressionSyntax call => call.CloseParenthesisToken.Location.Span.Start,
        NewExpressionSyntax creation => creation.CloseDelimiterToken.Location.Span.Start,
        IndexExpressionSyntax index => index.CloseBracketToken.Location.Span.Start,
        ConstructorDeclarationSyntax { BaseCloseParenthesisToken: { } close } =>
            close.Location.Span.Start,
        _ => -1,
    };
}
