using System.Collections.Immutable;
namespace Xenon.Compiler.Semantics.Symbols;

/// <summary>Presentation only: these formats must not be used for type identity or native names.</summary>
public enum SymbolDisplayFormat
{
    ShortName,
    QualifiedName,
    Signature,
    QualifiedSignature,
    Declaration,
    /// <summary>Qualified member name and parameter types, without return type or parameter names.</summary>
    Diagnostic,
    /// <summary>Member signature followed by its declared generic constraints.</summary>
    ConstrainedSignature,
}

/// <summary>Compiler-owned formatting for symbols. Embedded types always use the type display API.</summary>
public static class SymbolDisplay
{
    public static string ToDisplayString(Symbol symbol, SymbolDisplayFormat format = SymbolDisplayFormat.Signature)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        if (!Enum.IsDefined(format)) throw new ArgumentOutOfRangeException(nameof(format));
        if (format == SymbolDisplayFormat.ConstrainedSignature)
        {
            IEnumerable<GenericParameterSymbol> parameters = symbol switch
            {
                FunctionSymbol function => function.TypeParameters,
                StructTypeSymbol structure => structure.TypeParameters,
                InterfaceTypeSymbol contract => contract.TypeParameters,
                _ => [],
            };
            return ToDisplayString(symbol, SymbolDisplayFormat.Signature) + string.Concat(parameters
                .Where(parameter => !parameter.Constraints.IsEmpty)
                .Select(parameter => $" where {parameter.Name} : {string.Join(", ", parameter.Constraints.Select(
                    constraint => ToDisplayString(constraint.Target, SymbolDisplayFormat.ShortName)))}"));
        }

        bool qualified = format is SymbolDisplayFormat.QualifiedName or SymbolDisplayFormat.QualifiedSignature or SymbolDisplayFormat.Diagnostic;
        TypeDisplayFormat typeFormat = format is SymbolDisplayFormat.QualifiedName or SymbolDisplayFormat.QualifiedSignature
            ? TypeDisplayFormat.FullyQualified : TypeDisplayFormat.Short;
        if (symbol is TypeSymbol type)
        {
            string display = type.ToDisplayString(qualified ? TypeDisplayFormat.FullyQualified : typeFormat);
            return format == SymbolDisplayFormat.Declaration && type is DeclaredTypeSymbol declared
                ? TypeDeclaration(declared, display)
                : display;
        }
        if (symbol is TemplateSymbol template)
        {
            string display = qualified ? template.QualifiedName : template.Name;
            return format == SymbolDisplayFormat.Declaration
                ? $"{AccessibilityFacts.ToDisplayText(template.Accessibility)} template {display}"
                : display;
        }

        string name = GetName(symbol, qualified);
        if (format is SymbolDisplayFormat.ShortName or SymbolDisplayFormat.QualifiedName) return name;

        bool diagnostic = format == SymbolDisplayFormat.Diagnostic;
        string displayText = symbol switch
        {
            FunctionSymbol function => Function(function, name, typeFormat, diagnostic),
            IndexerSymbol indexer => Indexer(indexer.Type, indexer.Parameters, indexer.IsReadonly, name, typeFormat, diagnostic),
            InterfaceIndexerSymbol indexer => Indexer(indexer.Type, indexer.Parameters, indexer.IsReadonly, name, typeFormat, diagnostic),
            FieldSymbol field => diagnostic ? name : $"{VariableType(field.Type, field.IsReadonly, typeFormat)} {name}",
            PropertySymbol property => diagnostic ? name : Accessor(property.Type, property.IsReadonly, name, typeFormat),
            InterfacePropertySymbol property => diagnostic ? name : Accessor(property.Type, property.IsReadonly, name, typeFormat),
            TemplateMethodRequirementSymbol method => TemplateMethod(method, name, typeFormat, diagnostic),
            TemplateConstructorRequirementSymbol constructor =>
                $"{name}({Parameters(constructor.Parameters, typeFormat, !diagnostic)})",
            TemplatePropertyRequirementSymbol property => diagnostic ? name : Accessor(property.Type, property.IsReadonly, name, typeFormat),
            TemplateIndexerRequirementSymbol indexer => Indexer(indexer.Type, indexer.Parameters, indexer.IsReadonly, name, typeFormat, diagnostic),
            SyntheticMemberSymbol { MemberKind: SyntheticMemberKind.Method } member =>
                SyntheticMethod(member, name, typeFormat, diagnostic),
            SyntheticMemberSymbol member => diagnostic ? name : $"{member.Type.ToDisplayString(typeFormat)} {name}",
            ConstantSymbol constant => diagnostic ? name : $"const {constant.Type.ToDisplayString(typeFormat)} {name}",
            VariableSymbol variable => diagnostic ? name : $"{VariableType(variable.Type, variable.IsReadonly, typeFormat)} {name}",
            _ => name,
        };
        return format == SymbolDisplayFormat.Declaration ? Modifiers(symbol) + displayText : displayText;
    }

    private static string GetName(Symbol symbol, bool qualified)
    {
        static string Part(Symbol part) => part is FunctionSymbol function
            ? function.AccessorKind switch
            {
                AccessorKind.Getter => "get",
                AccessorKind.Setter => "set",
                _ when function.AllocationOperation != AllocationOperation.None =>
                    (function.AllocationOperation switch {
                        AllocationOperation.Construct => "@", AllocationOperation.Deallocate => "-", _ => "+" }) +
                    function.ContainingType!.Name,
                _ => part.Name,
            }
            : part.Name;
        if (!qualified) return Part(symbol);
        var parts = new Stack<string>();
        for (Symbol? current = symbol; current is not null; current = current.ContainingSymbol)
        {
            string part = Part(current);
            if (part.Length != 0) parts.Push(part);
        }
        return string.Join('.', parts);
    }

    /// <summary>A member-style extension call supplies its receiver before the visible argument list.</summary>
    public static string CallSignature(Symbol symbol, bool receiverSupplied = false,
        GenericParameterSymbol? templateReceiver = null) => symbol switch
    {
        FunctionSymbol { IsExtension: true } function when receiverSupplied =>
            Function(function, GetName(function, false), TypeDisplayFormat.Short, diagnostic: false, receiverSupplied: true),
        TemplateMethodRequirementSymbol method => TemplateMethod(method, method.Name, TypeDisplayFormat.Short, false, templateReceiver),
        TemplateIndexerRequirementSymbol indexer => Indexer(indexer.Type, indexer.Parameters, indexer.IsReadonly,
            indexer.Name, TypeDisplayFormat.Short, false, templateReceiver),
        TemplatePropertyRequirementSymbol property => Accessor(property.Type, property.IsReadonly, property.Name,
            TypeDisplayFormat.Short, templateReceiver),
        TemplateConstructorRequirementSymbol constructor when templateReceiver is not null =>
            $"{templateReceiver.Name}({Parameters(constructor.Parameters, TypeDisplayFormat.Short, true, templateReceiver)})",
        _ => symbol.ToDisplayString(SymbolDisplayFormat.Signature),
    };

    public static string ParameterDisplay(ParameterSymbol parameter, GenericParameterSymbol? templateReceiver = null) =>
        $"{VariableType(parameter.Type, parameter.IsReadonly, TypeDisplayFormat.Short, templateReceiver)} {parameter.Name}";

    private static string Function(FunctionSymbol function, string name, TypeDisplayFormat format, bool diagnostic,
        bool receiverSupplied = false)
    {
        if (!function.TypeParameters.IsEmpty)
            name += $"<{string.Join(", ", function.TypeParameters.Select(parameter => parameter.Name))}>";
        string receiverModifier = function.IsExtension && !receiverSupplied && !diagnostic ? "this " : "";
        var parameters = receiverSupplied ? function.Parameters.RemoveAt(0) : function.Parameters;
        string signature = $"{name}({receiverModifier}{Parameters(parameters, format, !diagnostic)})";
        if (diagnostic) return signature;
        if (function.FunctionKind is FunctionKind.Constructor or FunctionKind.Destructor ||
            function.AllocationOperation != AllocationOperation.None)
            return signature;
        return (function.IsAsync ? "async " : "") + $"{function.ReturnType.ToDisplayString(format)} " +
               (function.IsReadonly ? "readonly " : "") + signature;
    }

    private static string Accessor(TypeSymbol type, bool isReadonly, string name, TypeDisplayFormat format,
        GenericParameterSymbol? templateReceiver = null) =>
        $"{type.ToDisplayString(format, templateReceiver)} {(isReadonly ? "readonly " : "")}{name}";

    private static string Indexer(TypeSymbol type, ImmutableArray<ParameterSymbol> parameters, bool isReadonly,
        string name, TypeDisplayFormat format, bool diagnostic, GenericParameterSymbol? templateReceiver = null)
    {
        string signature = $"{name}[{Parameters(parameters, format, !diagnostic, templateReceiver)}]";
        return diagnostic ? signature : Accessor(type, isReadonly, signature, format, templateReceiver);
    }

    private static string SyntheticMethod(SyntheticMemberSymbol member, string name,
        TypeDisplayFormat format, bool diagnostic)
    {
        string signature = $"{name}({Parameters(member.Parameters, format, !diagnostic)})";
        return diagnostic ? signature : $"{member.ReturnType.ToDisplayString(format)} {signature}";
    }

    private static string TemplateMethod(TemplateMethodRequirementSymbol method, string name,
        TypeDisplayFormat format, bool diagnostic, GenericParameterSymbol? templateReceiver = null)
    {
        string signature = $"{name}({Parameters(method.Parameters, format, !diagnostic, templateReceiver)})";
        return diagnostic ? signature : $"{method.ReturnType.ToDisplayString(format, templateReceiver)} " +
            (method.IsReadonly ? "readonly " : "") + signature;
    }

    private static string Parameters(ImmutableArray<ParameterSymbol> parameters, TypeDisplayFormat format, bool includeNames,
        GenericParameterSymbol? templateReceiver = null) =>
        string.Join(", ", parameters.Select(parameter => includeNames
            ? $"{VariableType(parameter.Type, parameter.IsReadonly, format, templateReceiver)} {parameter.Name}"
            : parameter.Type.ToDisplayString(format, templateReceiver)));

    private static string VariableType(TypeSymbol type, bool isReadonly, TypeDisplayFormat format,
        GenericParameterSymbol? templateReceiver = null)
    {
        string display = type.ToDisplayString(format, templateReceiver);
        if (!isReadonly) return display;
        // Pointer binding readonly and pointee readonly are independent qualifiers.
        if (type is PointerTypeSymbol) return display + " readonly";
        // For other source forms a single prefix can qualify both the binding and
        // a nested reference (including arrays of references). Reuse type rendering.
        return display.StartsWith("readonly ", StringComparison.Ordinal) ? display : "readonly " + display;
    }

    private static string TypeDeclaration(DeclaredTypeSymbol type, string display)
    {
        string modifiers = AccessibilityFacts.ToDisplayText(type.Accessibility) + " ";
        if (type is StructTypeSymbol structure)
        {
            if (structure.IsReadonly) modifiers += "readonly ";
            if (structure.IsStatic) modifiers += "static ";
            else if (structure.IsSealed) modifiers += "sealed ";
            if (structure.IsAbstract) modifiers += "abstract ";
        }
        string kind = type is StructTypeSymbol { IsAllocator: true } ? "allocator" : type.DeclarationKind;
        return $"{modifiers}{kind} {display}";
    }

    private static string Modifiers(Symbol symbol) => symbol switch
    {
        NamespaceSymbol => "namespace ",
        FunctionSymbol function => MemberModifiers(function.Accessibility, function.IsStatic, function.IsAbstract,
            function.IsVirtual, function.IsOverride) + (function.IsExtern ? "extern " : function.IsExport ? "export " : ""),
        FieldSymbol field => MemberModifiers(field.Accessibility, field.IsStatic) +
            (field.IsThreadLocal ? "threadlocal " : field.IsAllocatorField ? "allocator " : ""),
        PropertySymbol property => MemberModifiers(property.Accessibility, property.IsStatic,
            property.IsAbstract, property.IsVirtual, property.IsOverride),
        IndexerSymbol indexer => MemberModifiers(indexer.Accessibility, indexer.IsStatic,
            indexer.IsAbstract, indexer.IsVirtual, indexer.IsOverride),
        InterfacePropertySymbol => "public abstract ",
        InterfaceIndexerSymbol => "public abstract ",
        TemplateMemberRequirementSymbol requirement =>
            MemberModifiers(requirement.Accessibility, requirement.IsStatic),
        ConstantSymbol constant when constant.ContainingSymbol is NamespaceSymbol =>
            AccessibilityFacts.ToDisplayText(constant.Accessibility) + " ",
        _ => "",
    };

    private static string MemberModifiers(Accessibility accessibility, bool isStatic, bool isAbstract = false,
        bool isVirtual = false, bool isOverride = false) =>
        AccessibilityFacts.ToDisplayText(accessibility) + " "
        + (isStatic ? "static " : "")
        + (isAbstract ? "abstract " : "")
        + (isVirtual ? "virtual " : "")
        + (isOverride ? "override " : "");
}
