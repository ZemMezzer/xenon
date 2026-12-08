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
            StructTypeSymbol => EditorSymbolKind.Struct,
            InterfaceTypeSymbol => EditorSymbolKind.Interface,
            EnumTypeSymbol => EditorSymbolKind.Enum,
            GenericParameterSymbol => EditorSymbolKind.TypeParameter,
            ErrorTypeSymbol => EditorSymbolKind.Unclassified,
            ConstantSymbol { ContainingSymbol: EnumTypeSymbol } => EditorSymbolKind.EnumMember,
            FunctionSymbol function => GetFunctionKind(function.FunctionKind),
            IndexerSymbol or InterfaceIndexerSymbol or TemplateIndexerRequirementSymbol => EditorSymbolKind.Indexer,
            TemplateMethodRequirementSymbol => EditorSymbolKind.Method,
            TemplateConstructorRequirementSymbol => EditorSymbolKind.Constructor,
            SyntheticMemberSymbol { MemberKind: SyntheticMemberKind.Method } => EditorSymbolKind.Method,
            AliasSymbol alias => GetKind(alias.Target),
            _ => GetCategory(symbol.Kind),
        };
    }

    // Constructors only supply named enum values. Missing named members are build errors (CS8509).
#pragma warning disable CS8524
    private static EditorSymbolKind GetFunctionKind(FunctionKind kind) => kind switch
    {
        FunctionKind.Constructor or FunctionKind.AllocationConstructor => EditorSymbolKind.Constructor,
        FunctionKind.Destructor => EditorSymbolKind.Destructor,
        FunctionKind.Method => EditorSymbolKind.Method,
        FunctionKind.Ordinary or FunctionKind.InstanceInitializer or FunctionKind.ThreadLocalInitializer or
            FunctionKind.DestructorGlue or FunctionKind.OwnershipDestructor or FunctionKind.StorageDestructor or
            FunctionKind.FunctionValueDestructor => EditorSymbolKind.Function,
    };

    private static EditorSymbolKind GetCategory(SymbolKind kind) => kind switch
    {
        SymbolKind.Namespace => EditorSymbolKind.Namespace,
        SymbolKind.Type => EditorSymbolKind.Type,
        SymbolKind.Function => EditorSymbolKind.Function,
        SymbolKind.Field => EditorSymbolKind.Field,
        SymbolKind.Property => EditorSymbolKind.Property,
        SymbolKind.Constant => EditorSymbolKind.Constant,
        SymbolKind.Parameter => EditorSymbolKind.Parameter,
        SymbolKind.LocalVariable => EditorSymbolKind.LocalVariable,
        SymbolKind.Template => EditorSymbolKind.Template,
        SymbolKind.TypeParameter => EditorSymbolKind.TypeParameter,
        SymbolKind.Error or SymbolKind.Alias => EditorSymbolKind.Unclassified,
    };
#pragma warning restore CS8524

    public static bool IsEditorVisible(Symbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        if (symbol.Name.Length == 0 || symbol is ErrorSymbol or ErrorTypeSymbol || HasReservedName(symbol)) return false;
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
