using System.Runtime.CompilerServices;
using Xenon.Compiler.Semantics;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;

namespace Xenon.ProjectSystem.LanguageServices;

public sealed partial class DocumentLanguageServices
{
    // A compiler model belongs to one tree in one compilation, including its dependencies.
    private static readonly ConditionalWeakTable<SemanticModel, ClassifiedSpan[]> Classifications = new();

    public async Task<ClassifiedSpan[]> GetSemanticClassificationsAsync()
    {
        SemanticModel model = await GetModelAsync().ConfigureAwait(false);
        if (!Classifications.TryGetValue(model, out var spans))
            spans = Classifications.GetValue(model, Classify);
        CancellationToken.ThrowIfCancellationRequested();
        return (ClassifiedSpan[])spans.Clone();
    }

    private ClassifiedSpan[] Classify(SemanticModel model)
    {
        var tokens = new List<(TextSpan Span, ClassificationKind Type, ClassificationModifiers Modifiers, int Priority)>();
        var writes = new HashSet<TextSpan>();
        AddLanguageTokens(Document.SyntaxTree, tokens, writes, model);
        foreach (Symbol symbol in model.GetDeclaredSymbols(CancellationToken)
                     .Where(EditorSymbolClassifier.IsEditorVisible))
            foreach (TextLocation location in symbol.Locations.Where(location =>
                         location.Source.FileId == Document.SourceFileId))
            {
                ClassificationKind? type = SemanticTokenType(symbol, declaration: true);
                if (type.HasValue)
                    tokens.Add((location.Span, type.Value, SemanticModifiers(symbol, declaration: true),
                        symbol is IndexerSymbol or InterfaceIndexerSymbol or
                            FunctionSymbol { OperatorKind: OperatorKind.Await } ? 4 : 2));
            }
        foreach (ResolvedSymbolReference reference in model.GetResolvedReferences(CancellationToken))
            if (EditorSymbolClassifier.IsEditorVisible(reference.Symbol) &&
                reference.Location.Source.FileId == Document.SourceFileId)
            {
                ClassificationKind? type = reference.Kind == ResolvedReferenceKind.ExtensionCall
                    ? SemanticTokenType(EditorSymbolKind.Method)
                    : SemanticTokenType(reference.Symbol, declaration: false);
                var span = reference.Location.Span;
                if (type.HasValue && GetTokenAtPosition(span.Start)?.Location.Span == span)
                    tokens.Add((span, type.Value,
                        SemanticModifiers(reference.Symbol, declaration: false) |
                        (writes.Contains(span) ? ClassificationModifiers.Modification : ClassificationModifiers.None),
                        reference.Symbol is FunctionSymbol { FunctionKind: FunctionKind.Constructor } ? 4 : 1));
            }
        return OrderClassifications(tokens);
    }

    public ClassifiedSpan[] GetSyntaxClassifications()
    {
        var tokens = new List<(TextSpan Span, ClassificationKind Type, ClassificationModifiers Modifiers, int Priority)>();
        AddLanguageTokens(Document.SyntaxTree, tokens);
        return OrderClassifications(tokens);
    }

    private static ClassifiedSpan[] OrderClassifications(
        List<(TextSpan Span, ClassificationKind Type, ClassificationModifiers Modifiers, int Priority)> tokens) =>
        tokens.Where(item => item.Span.Length > 0).GroupBy(item => item.Span)
            .Select(group => group.OrderByDescending(item => item.Priority).First()).OrderBy(item => item.Span.Start)
            .Select(item => new ClassifiedSpan(item.Span, item.Type, item.Modifiers)).ToArray();

    private void AddLanguageTokens(SyntaxTree tree,
        List<(TextSpan Span, ClassificationKind Type, ClassificationModifiers Modifiers, int Priority)> tokens,
        HashSet<TextSpan>? writes = null, SemanticModel? model = null)
    {
        // The declaration map stores the innermost namespace for this syntax
        // node. Every identifier in its qualified name is still a namespace.
        foreach (SyntaxToken part in tree.Root.Namespace.NameParts)
            tokens.Add((part.Location.Span, ClassificationKind.Namespace, ClassificationModifiers.Declaration, 3));
        foreach (TextSpan directive in tree.ConditionalDirectives)
            tokens.Add((directive, ClassificationKind.Macro, 0, 3));

        var typeDelimiters = new HashSet<int>();
        var contextualIdentifiers = new HashSet<int>();
        foreach (SyntaxNode node in SyntaxNavigator.DescendantNodesAndSelf(tree.Root))
        {
            CancellationToken.ThrowIfCancellationRequested();
            switch (node)
            {
                case TypeArgumentListSyntax arguments: AddDelimiters(arguments.LessToken, arguments.GreaterToken); break;
                case GenericParameterListSyntax parameters: AddDelimiters(parameters.LessToken, parameters.GreaterToken); break;
                case CastExpressionSyntax cast: AddDelimiters(cast.LessToken, cast.GreaterToken); break;
            }
            SyntaxToken? nameToken = node switch
            {
                NameExpressionSyntax identifier => identifier.IdentifierToken,
                ParameterSyntax parameter => parameter.IdentifierToken,
                _ => null,
            };
            if (nameToken is { Kind: SyntaxKind.IdentifierToken } && SyntaxFacts.IsKeyword(SyntaxFacts.GetKeywordKind(nameToken.Text)))
                contextualIdentifiers.Add(nameToken.Location.Span.Start);
            if (node is ParameterSyntax { ThisKeyword: { } modifier })
                tokens.Add((modifier.Location.Span, ClassificationKind.Modifier, 0, 4));
            else if (node is CallExpressionSyntax { TypeArguments: null, Target: NameExpressionSyntax name } &&
                SyntaxFacts.IsContextualOperation(name.IdentifierToken.Text) &&
                model?.GetSymbolInfo(name, CancellationToken).Symbol is not (VariableSymbol or FieldSymbol))
                tokens.Add((name.IdentifierToken.Location.Span, ClassificationKind.LifetimeOperation, ClassificationModifiers.DefaultLibrary, 3));
            if (writes is null) continue;
            switch (node)
            {
                case AssignmentExpressionSyntax assignment: AddWrite(assignment.Target); break;
                case CompareExchangeExpressionSyntax exchange: AddWrite(exchange.Target); break;
                case SwapExpressionSyntax swap: AddWrite(swap.Left); AddWrite(swap.Right); break;
                case UnaryExpressionSyntax { OperatorToken.Kind: SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken } prefix:
                    AddWrite(prefix.Operand); break;
                case PostfixUnaryExpressionSyntax postfix: AddWrite(postfix.Operand); break;
            }
        }

        foreach (SyntaxToken token in tree.Tokens)
        {
            CancellationToken.ThrowIfCancellationRequested();
            if (ClassifyLanguageToken(token.Kind) is not { } type) continue;
            TextSpan span = token.Location.Span;
            if (contextualIdentifiers.Contains(span.Start)) continue;
            int start = span.Start;
            // The parser can split >>= into two delimiters and an assignment.
            while (start < span.End && typeDelimiters.Contains(start)) start++;
            if (start < span.End)
                tokens.Add((TextSpan.FromBounds(start, span.End), type,
                    SyntaxFacts.IsPrimitiveTypeKeyword(token.Kind) ? ClassificationModifiers.DefaultLibrary : 0, 3));
        }

        void AddDelimiters(SyntaxToken open, SyntaxToken close)
        {
            if (!open.IsMissing) typeDelimiters.Add(open.Location.Span.Start);
            if (!close.IsMissing) typeDelimiters.Add(close.Location.Span.Start);
        }

        void AddWrite(ExpressionSyntax target)
        {
            while (target is ParenthesizedExpressionSyntax grouped) target = grouped.Expression;
            var token = target switch
            {
                NameExpressionSyntax name => name.IdentifierToken,
                MemberAccessExpressionSyntax member => member.MemberToken,
                IndexExpressionSyntax index => index.OpenBracketToken,
                _ => null,
            };
            if (token is not null) writes!.Add(token.Location.Span);
        }
    }

    public static ClassificationKind? ClassifyLanguageToken(SyntaxKind kind) => kind switch
    {
        _ when SyntaxFacts.IsPrimitiveTypeKeyword(kind) => ClassificationKind.BaseTypeKeyword,
        SyntaxKind.ConstKeyword or SyntaxKind.ReadonlyKeyword or SyntaxKind.StaticKeyword or SyntaxKind.ThreadLocalKeyword or
            SyntaxKind.VirtualKeyword or SyntaxKind.OverrideKeyword or SyntaxKind.AbstractKeyword or
            SyntaxKind.ExternKeyword or SyntaxKind.ExportKeyword or SyntaxKind.PublicKeyword or
            SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword or
            SyntaxKind.SealedKeyword or SyntaxKind.OperatorKeyword or SyntaxKind.AsyncKeyword => ClassificationKind.Modifier,
        SyntaxKind.UniqueKeyword or SyntaxKind.SharedKeyword or SyntaxKind.WeakKeyword or
            SyntaxKind.StorageKeyword or SyntaxKind.PinKeyword or SyntaxKind.AtomicKeyword or
            SyntaxKind.FunctionKeyword => ClassificationKind.TypeKeyword,
        SyntaxKind.NewKeyword or SyntaxKind.MoveKeyword or SyntaxKind.LockKeyword or SyntaxKind.AwaitKeyword => ClassificationKind.ValueKeyword,
        SyntaxKind.FreeKeyword => ClassificationKind.LifetimeOperation,
        SyntaxKind.SwitchKeyword or SyntaxKind.CaseKeyword or SyntaxKind.DefaultKeyword or
            SyntaxKind.IfKeyword or SyntaxKind.ElseKeyword or SyntaxKind.WhileKeyword or SyntaxKind.DoKeyword or
            SyntaxKind.ForKeyword or SyntaxKind.BreakKeyword or SyntaxKind.ContinueKeyword or
            SyntaxKind.TryKeyword or SyntaxKind.CatchKeyword or SyntaxKind.FinallyKeyword or SyntaxKind.ThrowKeyword or
            SyntaxKind.ReturnKeyword => ClassificationKind.ControlKeyword,
        SyntaxKind.UsingKeyword or SyntaxKind.NamespaceKeyword or SyntaxKind.StructKeyword or SyntaxKind.AllocatorKeyword or
            SyntaxKind.InterfaceKeyword or SyntaxKind.TemplateKeyword or SyntaxKind.WhereKeyword or
            SyntaxKind.EnumKeyword or SyntaxKind.VarKeyword => ClassificationKind.DeclarationKeyword,
        SyntaxKind.GetKeyword or SyntaxKind.SetKeyword or SyntaxKind.BaseKeyword or
            SyntaxKind.ThisKeyword or SyntaxKind.SizeOfKeyword or SyntaxKind.AlignOfKeyword or
            SyntaxKind.OffsetOfKeyword or SyntaxKind.CastKeyword or SyntaxKind.BitCastKeyword => ClassificationKind.ExpressionKeyword,
        SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword or SyntaxKind.NullKeyword => ClassificationKind.LiteralKeyword,
        SyntaxKind.IntegerLiteralToken or SyntaxKind.FloatingPointLiteralToken => ClassificationKind.Number,
        SyntaxKind.StringLiteralToken or SyntaxKind.CharacterLiteralToken => ClassificationKind.String,
        SyntaxKind.ArrowToken or SyntaxKind.FatArrowToken or SyntaxKind.CompareExchangeArrowToken or
            SyntaxKind.SwapToken or SyntaxKind.AtToken => ClassificationKind.Operator,
        _ when SyntaxFacts.GetUnaryOperatorPrecedence(kind) != 0 || SyntaxFacts.GetBinaryOperatorPrecedence(kind) != 0 ||
            SyntaxFacts.IsAssignmentOperator(kind) => ClassificationKind.Operator,
        _ => null,
    };

#pragma warning disable CS8524 // Only named internal categories reach this switch.
    private static ClassificationKind? SemanticTokenType(EditorSymbolKind kind) => kind switch
    {
        EditorSymbolKind.Namespace => ClassificationKind.Namespace,
        EditorSymbolKind.Type or EditorSymbolKind.Struct => ClassificationKind.Type,
        EditorSymbolKind.Interface or EditorSymbolKind.Template => ClassificationKind.Interface,
        EditorSymbolKind.Enum => ClassificationKind.Enum,
        EditorSymbolKind.EnumMember => ClassificationKind.EnumMember,
        EditorSymbolKind.Function => ClassificationKind.Function,
        EditorSymbolKind.Method => ClassificationKind.Method,
        // Constructors are spelled with their containing type's name and should
        // therefore receive the same editor color as that type.
        EditorSymbolKind.Constructor or EditorSymbolKind.Destructor => ClassificationKind.Type,
        EditorSymbolKind.Property => ClassificationKind.Property,
        EditorSymbolKind.Indexer => ClassificationKind.Property,
        EditorSymbolKind.Field => ClassificationKind.Field,
        EditorSymbolKind.Parameter => ClassificationKind.Parameter,
        EditorSymbolKind.LocalVariable => ClassificationKind.Variable,
        EditorSymbolKind.Constant => ClassificationKind.Constant,
        EditorSymbolKind.TypeParameter => ClassificationKind.TypeParameter,
        EditorSymbolKind.Unclassified => null,
    };
#pragma warning restore CS8524

    private static ClassificationKind? SemanticTokenType(Symbol symbol, bool declaration)
    {
        if (declaration && symbol is IndexerSymbol or InterfaceIndexerSymbol)
            return ClassificationKind.ExpressionKeyword;
        if (IsImplicitSetterValue(symbol))
            return ClassificationKind.Modifier;
        return SemanticTokenType(EditorSymbolClassifier.GetKind(symbol));
    }

    private static bool IsImplicitSetterValue(Symbol symbol)
    {
        if (symbol is not ParameterSymbol
            {
                Name: "value",
                IsSourceDefined: false,
                ContainingSymbol: FunctionSymbol accessor,
            })
            return false;
        return accessor.AccessorKind == AccessorKind.Setter;
    }

    private static ClassificationModifiers SemanticModifiers(Symbol symbol, bool declaration)
    {
        var value = declaration ? ClassificationModifiers.Declaration : ClassificationModifiers.None;
        if (declaration && symbol.IsDefinition) value |= ClassificationModifiers.Definition;
        if (symbol is FieldSymbol { IsStatic: true } or FunctionSymbol { IsStatic: true } or
            StructTypeSymbol { IsStatic: true } or PropertySymbol { IsStatic: true } or
            IndexerSymbol { IsStatic: true }) value |= ClassificationModifiers.Static;
        if (symbol is ConstantSymbol or VariableSymbol { IsReadonly: true } or FieldSymbol { IsReadonly: true } or
            FunctionSymbol { IsReadonly: true } or StructTypeSymbol { IsReadonly: true } or
            PropertySymbol { IsReadonly: true } or InterfacePropertySymbol { IsReadonly: true } or
            IndexerSymbol { IsReadonly: true } or InterfaceIndexerSymbol { IsReadonly: true })
            value |= ClassificationModifiers.Readonly;
        if (symbol is StructTypeSymbol { IsAbstract: true } or FunctionSymbol { IsAbstract: true } or
            PropertySymbol { IsAbstract: true } or IndexerSymbol { IsAbstract: true } or InterfaceTypeSymbol or
            InterfaceIndexerSymbol or InterfacePropertySymbol) value |= ClassificationModifiers.Abstract;
        if (symbol is FunctionSymbol { IsAsync: true }) value |= ClassificationModifiers.Async;
        if (symbol is SyntheticMemberSymbol) value |= ClassificationModifiers.DefaultLibrary;
        return value;
    }
}

public enum ClassificationKind
{
    Namespace,
    Type,
    Interface,
    Enum,
    EnumMember,
    Function,
    Method,
    Constructor,
    Property,
    Field,
    Parameter,
    Variable,
    Constant,
    TypeParameter,
    Modifier,
    Keyword,
    TypeKeyword,
    ValueKeyword,
    LifetimeOperation,
    ControlKeyword,
    DeclarationKeyword,
    ExpressionKeyword,
    BaseTypeKeyword,
    LiteralKeyword,
    Number,
    String,
    Operator,
    Macro,
}

[Flags]
public enum ClassificationModifiers
{
    None = 0, Declaration = 1, Definition = 2, Static = 4, Readonly = 8,
    Abstract = 16, Async = 32, Modification = 64, DefaultLibrary = 128,
}

public readonly record struct ClassifiedSpan(TextSpan Span, ClassificationKind Kind, ClassificationModifiers Modifiers);
