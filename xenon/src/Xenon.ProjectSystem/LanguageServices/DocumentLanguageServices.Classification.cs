using Xenon.Compiler.Semantics;
using Xenon.Compiler.Semantics.Symbols;
using Xenon.Compiler.Syntax;
using Xenon.Compiler.Text;

namespace Xenon.ProjectSystem.LanguageServices;

public sealed partial class DocumentLanguageServices
{
    public async Task<ClassifiedSpan[]> GetSemanticClassificationsAsync()
    {
        SemanticModel model = await GetModelAsync().ConfigureAwait(false);
        var tokens = new List<(TextSpan Span, ClassificationKind Type, ClassificationModifiers Modifiers, int Priority)>();
        foreach (Symbol symbol in model.GetDeclaredSymbols(CancellationToken)
                     .Where(EditorSymbolClassifier.IsEditorVisible))
            foreach (TextLocation location in symbol.Locations.Where(location =>
                         location.Source.FileId == Document.SourceFileId))
            {
                ClassificationKind? type = SemanticTokenType(symbol, declaration: true);
                if (type.HasValue)
                    tokens.Add((location.Span, type.Value, SemanticModifiers(symbol, declaration: true), 2));
            }
        foreach (ResolvedSymbolReference reference in model.GetResolvedReferences(CancellationToken))
            if (EditorSymbolClassifier.IsEditorVisible(reference.Symbol) &&
                reference.Location.Source.FileId == Document.SourceFileId)
            {
                ClassificationKind? type = reference.Kind == ResolvedReferenceKind.ExtensionCall
                    ? SemanticTokenType(EditorSymbolKind.Method)
                    : SemanticTokenType(reference.Symbol, declaration: false);
                if (type.HasValue)
                    tokens.Add((reference.Location.Span, type.Value,
                        SemanticModifiers(reference.Symbol, declaration: false),
                        reference.Symbol is FunctionSymbol { FunctionKind: FunctionKind.Constructor } ? 4 : 1));
            }
        AddLanguageTokens(Document.SyntaxTree, tokens);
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
        List<(TextSpan Span, ClassificationKind Type, ClassificationModifiers Modifiers, int Priority)> tokens)
    {
        // The declaration map stores the innermost namespace for this syntax
        // node. Every identifier in its qualified name is still a namespace.
        foreach (SyntaxToken part in tree.Root.Namespace.NameParts)
            tokens.Add((part.Location.Span, ClassificationKind.Namespace, ClassificationModifiers.Declaration, 3));

        foreach (SyntaxToken token in tree.Tokens)
        {
            CancellationToken.ThrowIfCancellationRequested();
            ClassificationKind? type = LanguageTokenType(token.Kind);
            if (type.HasValue)
                tokens.Add((token.Location.Span, type.Value, 0, 3));
        }

        foreach (SyntaxNode node in SyntaxNavigator.DescendantNodesAndSelf(tree.Root))
        {
            CancellationToken.ThrowIfCancellationRequested();
            if (node is ParameterSyntax { ThisKeyword: { } modifier })
                tokens.Add((modifier.Location.Span, ClassificationKind.Modifier, 0, 4));
            else if (node is CallExpressionSyntax { TypeArguments: null, Target: NameExpressionSyntax name } &&
                name.IdentifierToken.Text is "malloc" or "calloc" or "delete" or "destruct" or "resolve" or "reject")
                tokens.Add((name.IdentifierToken.Location.Span, ClassificationKind.LifetimeOperation, 0, 3));
        }
    }

    private static ClassificationKind? LanguageTokenType(SyntaxKind kind) => kind switch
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
            SyntaxKind.ReturnKeyword => ClassificationKind.ControlKeyword,
        SyntaxKind.UsingKeyword or SyntaxKind.NamespaceKeyword or SyntaxKind.StructKeyword or SyntaxKind.AllocatorKeyword or
            SyntaxKind.InterfaceKeyword or SyntaxKind.TemplateKeyword or SyntaxKind.WhereKeyword or
            SyntaxKind.EnumKeyword or SyntaxKind.VarKeyword => ClassificationKind.DeclarationKeyword,
        SyntaxKind.GetKeyword or SyntaxKind.SetKeyword or SyntaxKind.BaseKeyword or
            SyntaxKind.ThisKeyword or SyntaxKind.SizeOfKeyword or SyntaxKind.AlignOfKeyword or
            SyntaxKind.OffsetOfKeyword or SyntaxKind.CastKeyword or SyntaxKind.BitCastKeyword => ClassificationKind.ExpressionKeyword,
        SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword or SyntaxKind.NullKeyword or
            SyntaxKind.CharacterLiteralToken => ClassificationKind.LiteralKeyword,
        _ when SyntaxFacts.IsKeyword(kind) => ClassificationKind.Keyword,
        _ => null,
    };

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
        _ => null,
    };

    private static ClassificationKind? SemanticTokenType(Symbol symbol, bool declaration)
    {
        if (declaration && symbol is IndexerSymbol or InterfaceIndexerSymbol)
            return ClassificationKind.Modifier;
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
        if (symbol is FieldSymbol { IsStatic: true } or FunctionSymbol { IsStatic: true }) value |= ClassificationModifiers.Static;
        if (symbol is VariableSymbol { IsReadonly: true } or FieldSymbol { IsReadonly: true } or
            FunctionSymbol { IsReadonly: true }) value |= ClassificationModifiers.Readonly;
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
}

[Flags]
public enum ClassificationModifiers { None = 0, Declaration = 1, Definition = 2, Static = 4, Readonly = 8 }

public readonly record struct ClassifiedSpan(TextSpan Span, ClassificationKind Kind, ClassificationModifiers Modifiers);
