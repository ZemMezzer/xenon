using Xenon.Compiler.Semantics.Symbols;

namespace Xenon.Compiler.Semantics;

/// <summary>Protocol-independent editor classification shared by all tooling consumers.</summary>
public enum EditorSymbolKind
{
    Namespace,
    Struct,
    Interface,
    Enum,
    EnumMember,
    Function,
    Method,
    Constructor,
    Destructor,
    Property,
    Indexer,
    Field,
    Constant,
    Parameter,
    LocalVariable,
    Type,
    Template,
    TypeParameter,
    Unclassified,
}

public static class EditorSymbolClassifier
{
    public static EditorSymbolKind GetKind(Symbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        return symbol switch
        {
            NamespaceSymbol => EditorSymbolKind.Namespace,
            StructTypeSymbol => EditorSymbolKind.Struct,
            InterfaceTypeSymbol => EditorSymbolKind.Interface,
            TemplateSymbol => EditorSymbolKind.Template,
            GenericParameterSymbol => EditorSymbolKind.TypeParameter,
            EnumTypeSymbol => EditorSymbolKind.Enum,
            ConstantSymbol { ContainingSymbol: EnumTypeSymbol } => EditorSymbolKind.EnumMember,
            ConstantSymbol => EditorSymbolKind.Constant,
            FunctionSymbol { FunctionKind: FunctionKind.Constructor or FunctionKind.AllocationConstructor } => EditorSymbolKind.Constructor,
            FunctionSymbol { FunctionKind: FunctionKind.Destructor } => EditorSymbolKind.Destructor,
            FunctionSymbol { FunctionKind: FunctionKind.Method } => EditorSymbolKind.Method,
            FunctionSymbol => EditorSymbolKind.Function,
            FieldSymbol => EditorSymbolKind.Field,
            IndexerSymbol or InterfaceIndexerSymbol => EditorSymbolKind.Indexer,
            PropertySymbol or InterfacePropertySymbol => EditorSymbolKind.Property,
            TemplateMethodRequirementSymbol => EditorSymbolKind.Method,
            TemplateConstructorRequirementSymbol => EditorSymbolKind.Constructor,
            TemplateIndexerRequirementSymbol => EditorSymbolKind.Indexer,
            TemplatePropertyRequirementSymbol => EditorSymbolKind.Property,
            SyntheticMemberSymbol { MemberKind: SyntheticMemberKind.Method } => EditorSymbolKind.Method,
            SyntheticMemberSymbol => EditorSymbolKind.Property,
            ParameterSymbol => EditorSymbolKind.Parameter,
            LocalVariableSymbol => EditorSymbolKind.LocalVariable,
            AliasSymbol alias => GetKind(alias.Target),
            CaptureVariableSymbol capture => capture.Kind == SymbolKind.Parameter
                ? EditorSymbolKind.Parameter : EditorSymbolKind.LocalVariable,
            ErrorSymbol or ErrorTypeSymbol => EditorSymbolKind.Unclassified,
            TypeSymbol => EditorSymbolKind.Type,
            _ => throw new NotSupportedException($"No editor category for {symbol.GetType().Name}."),
        };
    }

    public static bool IsEditorVisible(Symbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        if (symbol is ErrorSymbol or ErrorTypeSymbol || HasReservedName(symbol)) return false;
        return symbol.IsUserVisible && (!symbol.IsCompilerGenerated || symbol is SyntheticMemberSymbol);
    }

    internal static bool HasReservedName(Symbol symbol)
    {
        for (Symbol? current = symbol; current is not null; current = current.ContainingSymbol)
            if (RuntimeAbiNames.IsReservedIdentifier(current.Name)) return true;
        return false;
    }

    public static bool CanRename(Symbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        return IsEditorVisible(symbol) && symbol.HasUserEditableIdentifier && symbol.IsSourceDefined &&
            symbol is not NamespaceSymbol and not AliasSymbol { Target: NamespaceSymbol } and not SyntheticMemberSymbol and not ErrorSymbol &&
            symbol is not FunctionSymbol { IsExtern: true };
    }
}
