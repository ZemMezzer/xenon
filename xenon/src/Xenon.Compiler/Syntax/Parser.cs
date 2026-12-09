using System.Collections.Immutable;
using Xenon.Compiler.Diagnostics;
using Xenon.Compiler.Text;

namespace Xenon.Compiler.Syntax;

internal sealed partial class Parser
{
    private readonly List<SyntaxToken> _tokens;
    private int _position;

    public Parser(ImmutableArray<SyntaxToken> tokens)
    {
        _tokens = tokens.Where(token => token.Kind != SyntaxKind.BadToken).ToList();
    }

    public DiagnosticBag Diagnostics { get; } = new();

    private SyntaxToken Current => Peek(0);

    public CompilationUnitSyntax ParseCompilationUnit()
    {
        var usings = ImmutableArray.CreateBuilder<UsingDirectiveSyntax>();
        if (AtKeywordCursor) OfferFileStart();
        while (Current.Kind == SyntaxKind.UsingKeyword)
        {
            usings.Add(ParseUsingDirective());
            if (AtKeywordCursor) OfferFileStart();
        }

        NamespaceDeclarationSyntax @namespace = ParseNamespaceDeclaration();
        bool namedNamespace = !@namespace.NamespaceKeyword.IsMissing && @namespace.NameParts.All(part => !part.IsMissing);
        var members = ImmutableArray.CreateBuilder<MemberDeclarationSyntax>();

        while (Current.Kind != SyntaxKind.EndOfFileToken)
        {
            int start = _position;

            if (Current.Kind == SyntaxKind.UsingKeyword)
            {
                Diagnostics.Report(Current.Location, "using directives must appear before the namespace declaration",
                    DiagnosticIds.UsingDirectiveOrder);
                ParseUsingDirective();
            }
            else
            {
                members.Add(ParseTopLevelDeclaration(namedNamespace));
            }

            if (_position == start)
            {
                NextToken();
            }
        }

        SyntaxToken endOfFile = MatchToken(SyntaxKind.EndOfFileToken);
        return new CompilationUnitSyntax(usings.ToImmutable(), @namespace, members.ToImmutable(), endOfFile);
    }

    private MemberDeclarationSyntax ParseTopLevelDeclaration(bool namedNamespace)
    {
        if (AtKeywordCursor) OfferTopLevel(accessibility: true);
        if (_keywordCursor is not null)
        {
            int modifiers = TypeModifierCount();
            if (modifiers > 0 && ReferenceEquals(Peek(modifiers), _keywordCursor)) Offer("struct", "allocator");
        }
        if (LooksLikeStructDeclaration())
        {
            var (access, secondaryAccess) = ParseAccessibilityModifiers();
            SyntaxToken? @readonly = null, @static = null, @sealed = null, @abstract = null;
            while (Current.Kind is SyntaxKind.ReadonlyKeyword or SyntaxKind.StaticKeyword or
                   SyntaxKind.SealedKeyword or SyntaxKind.AbstractKeyword)
            {
                SyntaxToken modifier = NextToken();
                SyntaxToken? previous = modifier.Kind switch
                {
                    SyntaxKind.ReadonlyKeyword => @readonly,
                    SyntaxKind.StaticKeyword => @static,
                    SyntaxKind.SealedKeyword => @sealed,
                    _ => @abstract,
                };
                if (previous is not null)
                    Diagnostics.Report(modifier.Location, modifier.Kind == SyntaxKind.AbstractKeyword
                        ? "duplicate abstract struct modifier"
                        : $"duplicate struct modifier '{modifier.Text}'",
                        DiagnosticIds.DuplicateModifier);
                else
                {
                    switch (modifier.Kind)
                    {
                        case SyntaxKind.ReadonlyKeyword: @readonly = modifier; break;
                        case SyntaxKind.StaticKeyword: @static = modifier; break;
                        case SyntaxKind.SealedKeyword: @sealed = modifier; break;
                        case SyntaxKind.AbstractKeyword: @abstract = modifier; break;
                    }
                }
            }

            ValidateTopLevelAccessibility(access, secondaryAccess, "struct");
            if (@static is not null && @readonly is not null)
                Diagnostics.Report(@readonly.Location, "static and readonly struct modifiers are incompatible",
                    DiagnosticIds.ModifierNotAllowed);
            if (@static is not null && @sealed is not null)
                Diagnostics.Report(@sealed.Location, "static and sealed struct modifiers are incompatible",
                    DiagnosticIds.ModifierNotAllowed);
            StructDeclarationSyntax declaration = ParseStructDeclaration(@static is not null);
            return declaration with
            {
                AccessModifierToken = access,
                SecondaryAccessModifierToken = secondaryAccess,
                ReadonlyKeyword = @readonly,
                StaticKeyword = @static,
                SealedKeyword = @sealed,
                AbstractKeyword = @abstract,
            };
        }

        var (topAccess, topSecondaryAccess) = ParseAccessibilityModifiers();
        if (AtKeywordCursor) OfferTopLevel(accessibility: topAccess is null);
        if (Current.Kind == SyntaxKind.AllocatorKeyword) ReportMisplacedAllocatorModifier();
        MemberDeclarationSyntax result = Current.Kind switch
        {
            SyntaxKind.EnumKeyword => ParseEnumDeclaration(),
            SyntaxKind.InterfaceKeyword => ParseInterfaceDeclaration(),
            SyntaxKind.TemplateKeyword => ParseTemplateDeclaration(),
            SyntaxKind.ConstKeyword => ParseModuleConstantDeclaration() with { AccessModifierToken = topAccess },
            _ => ParseFunctionDeclaration(namedNamespace, topAccess, topSecondaryAccess),
        };
        if (result is TypeDeclarationSyntax type)
        {
            ValidateTopLevelAccessibility(topAccess, topSecondaryAccess, "type");
            return type with { AccessModifierToken = topAccess, SecondaryAccessModifierToken = topSecondaryAccess };
        }
        if (result is FunctionDeclarationSyntax function)
        {
            ValidateTopLevelAccessibility(function.AccessModifierToken, function.SecondaryAccessModifierToken,
                "declaration", allowPrivate: true);
            return function;
        }
        ValidateTopLevelAccessibility(topAccess, topSecondaryAccess, "declaration");
        return result with { SecondaryAccessModifierToken = topSecondaryAccess };
    }

    private bool LooksLikeStructDeclaration()
    {
        int offset = TypeModifierCount();
        return Peek(offset).Kind == SyntaxKind.StructKeyword ||
            Peek(offset).Kind == SyntaxKind.AllocatorKeyword &&
            (Peek(offset + 1).Kind is SyntaxKind.StructKeyword or SyntaxKind.AllocatorKeyword ||
             Peek(offset + 1).Kind == SyntaxKind.IdentifierToken &&
             Peek(offset + 2).Kind is not (SyntaxKind.IdentifierToken or SyntaxKind.StarToken or SyntaxKind.OpenBracketToken));
    }

    private int TypeModifierCount()
    {
        int offset = 0;
        while (Peek(offset).Kind is SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or
               SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword or SyntaxKind.ReadonlyKeyword or
               SyntaxKind.StaticKeyword or SyntaxKind.SealedKeyword or SyntaxKind.AbstractKeyword)
            offset++;
        return offset;
    }

    private bool TryRecoverNestedType()
    {
        int offset = TypeModifierCount();
        SyntaxKind keyword = Peek(offset).Kind;
        if (keyword is not (SyntaxKind.StructKeyword or SyntaxKind.InterfaceKeyword or SyntaxKind.TemplateKeyword or SyntaxKind.EnumKeyword) &&
            !(keyword == SyntaxKind.AllocatorKeyword && Peek(offset + 1).Kind == SyntaxKind.StructKeyword))
            return false;

        Diagnostics.Report(Peek(offset).Location, "type declarations must appear at namespace scope", DiagnosticIds.UnexpectedToken);
        bool isStatic = false;
        for (int i = 0; i < offset; i++) isStatic |= NextToken().Kind == SyntaxKind.StaticKeyword;
        // Consume the entire nested declaration so its closing brace cannot end its parent.
        _ = keyword switch
        {
            SyntaxKind.InterfaceKeyword => (TypeDeclarationSyntax)ParseInterfaceDeclaration(),
            SyntaxKind.TemplateKeyword => ParseTemplateDeclaration(),
            SyntaxKind.EnumKeyword => ParseEnumDeclaration(),
            _ => ParseStructDeclaration(isStatic),
        };
        return true;
    }

    private void ValidateTopLevelAccessibility(SyntaxToken? access, SyntaxToken? secondary,
        string declaration, bool allowPrivate = false)
    {
        foreach (SyntaxToken modifier in new[] { access, secondary }.OfType<SyntaxToken>())
            if (modifier.Kind == SyntaxKind.ProtectedKeyword || !allowPrivate && modifier.Kind == SyntaxKind.PrivateKeyword)
                Diagnostics.Report(modifier.Location,
                    $"modifier '{modifier.Text}' is not allowed on a top-level {declaration}",
                    DiagnosticIds.ModifierNotAllowed);
    }

    private UsingDirectiveSyntax ParseUsingDirective()
    {
        SyntaxToken usingKeyword = MatchToken(SyntaxKind.UsingKeyword);
        SyntaxToken? alias = null;
        SyntaxToken? equals = null;

        if (Current.Kind == SyntaxKind.IdentifierToken && Peek(1).Kind == SyntaxKind.EqualsToken)
        {
            alias = NextToken();
            equals = MatchToken(SyntaxKind.EqualsToken);
        }

        var nameParts = ImmutableArray.CreateBuilder<SyntaxToken>();
        var dotTokens = ImmutableArray.CreateBuilder<SyntaxToken>();
        nameParts.Add(MatchToken(SyntaxKind.IdentifierToken));
        while (Current.Kind == SyntaxKind.DotToken)
        {
            dotTokens.Add(NextToken());
            nameParts.Add(MatchToken(SyntaxKind.IdentifierToken));
        }

        SyntaxToken semicolon = MatchToken(SyntaxKind.SemicolonToken);
        return new UsingDirectiveSyntax(
            usingKeyword,
            alias,
            equals,
            nameParts.ToImmutable(),
            dotTokens.ToImmutable(),
            semicolon);
    }

    private EnumDeclarationSyntax ParseEnumDeclaration()
    {
        SyntaxToken keyword = NextToken();
        SyntaxToken name = MatchToken(SyntaxKind.IdentifierToken);
        TypeSyntax? underlying = null;
        if (Current.Kind == SyntaxKind.ColonToken)
        {
            NextToken();
            underlying = ParseType();
        }
        MatchToken(SyntaxKind.OpenBraceToken);
        var members = ImmutableArray.CreateBuilder<EnumMemberDeclarationSyntax>();
        var staticFields = ImmutableArray.CreateBuilder<FieldDeclarationSyntax>();
        while (Current.Kind is not SyntaxKind.CloseBraceToken and not SyntaxKind.EndOfFileToken)
        {
            if (TryRecoverNestedType()) continue;
            // A method-shaped enum member is invalid. Consume its parameters and body
            // together so its closing brace cannot promote later members to free functions.
            if (Current.Kind == SyntaxKind.OpenParenthesisToken)
            {
                Diagnostics.Report(NextToken().Location, "an enum cannot declare methods", DiagnosticIds.UnexpectedToken);
                ParseParameterList();
                MatchToken(SyntaxKind.CloseParenthesisToken);
                ParseWhereClauses();
                if (Current.Kind == SyntaxKind.OpenBraceToken) ParseBlockStatement();
                continue;
            }
            int start = _position;
            if (Current.Kind is SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or
                SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword or SyntaxKind.StaticKeyword or
                SyntaxKind.ThreadLocalKeyword or SyntaxKind.ReadonlyKeyword or SyntaxKind.AllocatorKeyword)
            {
                var (access, secondaryAccess, @static, threadlocal, @virtual, @override, @abstract, @readonly, @async) =
                    ParseStructMemberModifiers(out SyntaxToken? allocatorField);
                SyntaxToken?[] modifiers = [access, secondaryAccess, @static, threadlocal, @virtual, @override, @abstract, @readonly, @async, allocatorField];
                ValidateMemberModifiers("enum static field", modifiers,
                    SyntaxKind.PublicKeyword, SyntaxKind.PrivateKeyword, SyntaxKind.InternalKeyword,
                    SyntaxKind.StaticKeyword, SyntaxKind.ThreadLocalKeyword, SyntaxKind.ReadonlyKeyword);
                foreach (SyntaxToken modifier in new[] { access, secondaryAccess }.OfType<SyntaxToken>()
                             .Where(token => token.Kind == SyntaxKind.ProtectedKeyword))
                    Diagnostics.Report(modifier.Location,
                        "protected accessibility is not allowed on an enum static field",
                        DiagnosticIds.ModifierNotAllowed);
                if (@static is null)
                    Diagnostics.Report(Current.Location, "enum fields must be explicitly static",
                        DiagnosticIds.ModifierNotAllowed);
                TypeSyntax fieldType = ParseType();
                SyntaxToken fieldName = MatchToken(SyntaxKind.IdentifierToken);
                SyntaxToken? equals = Current.Kind == SyntaxKind.EqualsToken ? NextToken() : null;
                ExpressionSyntax? initializer = equals is null ? null : ParseExpression();
                staticFields.Add(new FieldDeclarationSyntax(access, @static, threadlocal, @readonly,
                    fieldType, fieldName, equals, initializer, MatchToken(SyntaxKind.SemicolonToken))
                    { SecondaryAccessModifierToken = secondaryAccess });
                continue;
            }
            SyntaxToken member = MatchToken(SyntaxKind.IdentifierToken);
            ExpressionSyntax? value = null;
            if (Current.Kind == SyntaxKind.EqualsToken)
            {
                NextToken();
                value = ParseExpression();
            }
            members.Add(new EnumMemberDeclarationSyntax(member, value));
            if (Current.Kind == SyntaxKind.CloseBraceToken) break;
            MatchToken(SyntaxKind.CommaToken);
            if (_position == start) NextToken();
        }
        MatchToken(SyntaxKind.CloseBraceToken);
        return new EnumDeclarationSyntax(keyword, name, underlying, members.ToImmutable())
            { StaticFields = staticFields.ToImmutable() };
    }

    private StructDeclarationSyntax ParseStructDeclaration(bool isStatic)
    {
        if (Current.Kind == SyntaxKind.AllocatorKeyword && Peek(1).Kind is SyntaxKind.StructKeyword or SyntaxKind.AllocatorKeyword)
            ReportMisplacedAllocatorModifier();
        SyntaxToken structKeyword = Current.Kind == SyntaxKind.AllocatorKeyword ? NextToken() : MatchToken(SyntaxKind.StructKeyword);
        SyntaxToken identifier = MatchToken(SyntaxKind.IdentifierToken);
        GenericParameterListSyntax? typeParameters = ParseGenericParameterList();
        (SyntaxToken? colon, ImmutableArray<TypeSyntax> bases, ImmutableArray<SyntaxToken> baseCommas) = ParseBaseTypeList();
        ImmutableArray<WhereClauseSyntax> whereClauses = ParseWhereClauses(typeParameters is not null);
        SyntaxToken openBrace = MatchToken(SyntaxKind.OpenBraceToken);
        var members = ImmutableArray.CreateBuilder<TypeMemberDeclarationSyntax>();

        while (Current.Kind is not SyntaxKind.CloseBraceToken and not SyntaxKind.EndOfFileToken)
        {
            if (TryRecoverNestedType()) continue;
            int start = _position;
            (SyntaxToken? accessModifier, SyntaxToken? secondaryAccess, SyntaxToken? @static, SyntaxToken? threadlocal, SyntaxToken? @virtual, SyntaxToken? @override, SyntaxToken? @abstract, SyntaxToken? @readonly, SyntaxToken? @async) = ParseStructMemberModifiers(out SyntaxToken? allocatorField);
            if (AtKeywordCursor) OfferStructMembers(accessModifier, @static, threadlocal, @virtual ?? @override ?? @abstract, @readonly, @async, allocatorField);
            SyntaxToken?[] modifiers = [accessModifier, secondaryAccess, @static, threadlocal, @virtual, @override, @abstract, @readonly, @async, allocatorField];

            if (Current.Kind == SyntaxKind.ConstKeyword && @static is null && @readonly is null)
            {
                ValidateMemberModifiers("constant", modifiers, SyntaxKind.PublicKeyword, SyntaxKind.PrivateKeyword);
                members.Add(ParseStructConstantDeclaration() with
                    { AccessModifierToken = accessModifier, SecondaryAccessModifierToken = secondaryAccess });
                continue;
            }
            if (Current.Kind is SyntaxKind.AtToken or SyntaxKind.PlusToken or SyntaxKind.MinusToken)
            {
                SyntaxToken operation = NextToken();
                SyntaxToken name = MatchToken(SyntaxKind.IdentifierToken);
                bool allocator = structKeyword.Kind == SyntaxKind.AllocatorKeyword;
                bool contextConstructor = operation.Kind == SyntaxKind.AtToken;
                if (name.Text != identifier.Text)
                    Diagnostics.Report(name.Location, "allocation operation name must match its containing type", DiagnosticIds.InvalidAllocatorDeclaration);
                if (!contextConstructor && !allocator)
                    Diagnostics.Report(operation.Location,
                        "allocation operators +Type and -Type are only valid inside allocator types; use @Type for an allocation context constructor",
                        DiagnosticIds.InvalidAllocatorDeclaration);
                ValidateMemberModifiers(contextConstructor ? "allocation context constructor" : "allocation operator", modifiers, SyntaxKind.PublicKeyword,
                    SyntaxKind.PrivateKeyword, SyntaxKind.ProtectedKeyword, SyntaxKind.InternalKeyword,
                    SyntaxKind.VirtualKeyword, SyntaxKind.OverrideKeyword, SyntaxKind.AbstractKeyword);
                TypeSyntax result = new NamedTypeSyntax([new SyntaxToken(SyntaxKind.VoidKeyword, operation.Location, "void")], []);
                if (operation.Kind == SyntaxKind.PlusToken)
                    result = new PointerTypeSyntax(result, operation with { Kind = SyntaxKind.StarToken, Text = "*" });
                string internalName = contextConstructor ? "$allocationConstructor"
                    : operation.Kind == SyntaxKind.PlusToken ? "$allocate" : "$deallocate";
                members.Add(ParseMethodDeclaration(accessModifier, null,
                    contextConstructor ? @virtual : @virtual ?? operation, @override, @abstract, null, result,
                    name with { Text = internalName }) with
                    { AllocationOperatorToken = contextConstructor ? null : operation,
                        AllocationContextToken = contextConstructor ? operation : null,
                        SecondaryAccessModifierToken = secondaryAccess });
            }
            else if (Current.Kind == SyntaxKind.TildeToken)
            {
                ValidateMemberModifiers("destructor", modifiers, SyntaxKind.PublicKeyword, SyntaxKind.PrivateKeyword, SyntaxKind.VirtualKeyword, SyntaxKind.OverrideKeyword);
                members.Add(ParseDestructorDeclaration(accessModifier, @virtual, @override) with
                    { SecondaryAccessModifierToken = secondaryAccess });
            }
            else if (Current.Kind == SyntaxKind.IdentifierToken &&
                     string.Equals(Current.Text, identifier.Text, StringComparison.Ordinal) &&
                     Peek(1).Kind == SyntaxKind.OpenParenthesisToken)
            {
                ValidateMemberModifiers("constructor", modifiers, SyntaxKind.PublicKeyword, SyntaxKind.PrivateKeyword);
                members.Add(ParseConstructorDeclaration(accessModifier) with
                    { SecondaryAccessModifierToken = secondaryAccess });
            }
            else
            {
                TypeSyntax type = ParseType();
                SyntaxToken? trailingReadonly = ParseCallableOrAccessorReadonlyKeyword();
                if (Current.Kind == SyntaxKind.ThisKeyword)
                {
                    ValidateMemberModifiers("indexer", modifiers, SyntaxKind.PublicKeyword,
                        SyntaxKind.PrivateKeyword, SyntaxKind.StaticKeyword, SyntaxKind.VirtualKeyword,
                        SyntaxKind.OverrideKeyword, SyntaxKind.AbstractKeyword, SyntaxKind.ReadonlyKeyword);
                    (type, SyntaxToken? indexerReadonly) = FinishAccessorType(
                        type, @readonly, trailingReadonly, "indexer");
                    members.Add(ParseIndexerDeclaration(accessModifier, @static, @virtual, @override, @abstract, indexerReadonly, type) with
                        { SecondaryAccessModifierToken = secondaryAccess });
                    continue;
                }
                if (AtKeywordCursor) Offer("operator", "this");
                if (Current.Kind == SyntaxKind.OperatorKeyword)
                {
                    SyntaxToken operatorKeyword = NextToken();
                    if (AtKeywordCursor) Offer("await", "resolve", "reject", "implicit", "explicit");
                    SyntaxToken operatorKind = Current.Kind is SyntaxKind.OpenParenthesisToken or SyntaxKind.EndOfFileToken
                        ? MatchToken(SyntaxKind.IdentifierToken) : NextToken();
                    ValidateMemberModifiers("operator", modifiers, SyntaxKind.PublicKeyword,
                        SyntaxKind.PrivateKeyword, SyntaxKind.StaticKeyword, SyntaxKind.ReadonlyKeyword);
                    (type, trailingReadonly) = FinishMethodReturnType(type, @readonly, trailingReadonly);
                    members.Add(ParseMethodDeclaration(accessModifier, @static, @virtual, @override,
                        @abstract, trailingReadonly, type, operatorKind) with
                        { SecondaryAccessModifierToken = secondaryAccess, OperatorKeyword = operatorKeyword });
                    continue;
                }
                SyntaxToken memberIdentifier = MatchToken(SyntaxKind.IdentifierToken);
                if (Current.Kind == SyntaxKind.OpenParenthesisToken ||
                    isStatic && @static is not null && Current.Kind == SyntaxKind.LessToken)
                {
                    ValidateMemberModifiers("method", modifiers, SyntaxKind.PublicKeyword,
                        SyntaxKind.PrivateKeyword, SyntaxKind.StaticKeyword, SyntaxKind.VirtualKeyword,
                        SyntaxKind.OverrideKeyword, SyntaxKind.AbstractKeyword, SyntaxKind.ReadonlyKeyword, SyntaxKind.AsyncKeyword);
                    (type, trailingReadonly) = FinishMethodReturnType(type, @readonly, trailingReadonly);
                    members.Add(ParseMethodDeclaration(accessModifier, @static, @virtual, @override, @abstract, trailingReadonly, type, memberIdentifier,
                        allowTypeParameters: isStatic && @static is not null, isAsync: @async is not null) with
                        { SecondaryAccessModifierToken = secondaryAccess, AsyncKeyword = @async });
                }
                else if (Current.Kind == SyntaxKind.OpenBraceToken)
                {
                    ValidateMemberModifiers("property", modifiers, SyntaxKind.PublicKeyword,
                        SyntaxKind.PrivateKeyword, SyntaxKind.StaticKeyword, SyntaxKind.VirtualKeyword,
                        SyntaxKind.OverrideKeyword, SyntaxKind.AbstractKeyword, SyntaxKind.ReadonlyKeyword);
                    (type, SyntaxToken? propertyReadonly) = FinishAccessorType(
                        type, @readonly, trailingReadonly, "property");
                    members.Add(ParsePropertyDeclaration(accessModifier, @static, @virtual, @override, @abstract, propertyReadonly, type, memberIdentifier) with
                        { SecondaryAccessModifierToken = secondaryAccess });
                }
                else
                {
                    ValidateMemberModifiers("field", modifiers, SyntaxKind.AllocatorKeyword, SyntaxKind.PublicKeyword, SyntaxKind.PrivateKeyword, SyntaxKind.StaticKeyword, SyntaxKind.ThreadLocalKeyword, SyntaxKind.ReadonlyKeyword);
                    if (allocatorField is not null && (@static is not null || @readonly is not null ||
                        type.IsBindingReadonly() || type.GetQualifier(SyntaxKind.ConstKeyword) is not null))
                        Diagnostics.Report(allocatorField.Location, "allocator fields must be instance fields and cannot be const or readonly", DiagnosticIds.InvalidAllocatorField);
                    if (threadlocal is not null && @static is null)
                        Diagnostics.Report(threadlocal.Location, "threadlocal fields must be static",
                            DiagnosticIds.InvalidThreadLocalPlacement);
                    if (@readonly is not null && type.GetQualifier(SyntaxKind.ReadonlyKeyword) is not null && !type.Contains<PointerTypeSyntax>() && !type.Contains<ReferenceTypeSyntax>())
                        Diagnostics.Report(type.GetQualifier(SyntaxKind.ReadonlyKeyword)!.Location, "duplicate readonly field modifier",
                            DiagnosticIds.DuplicateModifier);
                    // On pointer fields a leading readonly qualifies the pointee.
                    if (@readonly is not null && (type.Contains<PointerTypeSyntax>() || type.Contains<ReferenceTypeSyntax>()) && type.GetQualifier(SyntaxKind.ReadonlyKeyword) is null)
                    {
                        type = new QualifiedTypeSyntax(type, @readonly);
                        @readonly = null;
                    }
                    SyntaxToken? equals = Current.Kind == SyntaxKind.EqualsToken ? NextToken() : null;
                    ExpressionSyntax? initializer = equals is null ? null : ParseExpression();
                    SyntaxToken semicolon = MatchToken(SyntaxKind.SemicolonToken);
                    members.Add(new FieldDeclarationSyntax(accessModifier, @static, threadlocal, @readonly, type, memberIdentifier, equals, initializer, semicolon)
                        { SecondaryAccessModifierToken = secondaryAccess, AllocatorKeyword = allocatorField });
                }
            }

            if (_position == start)
            {
                NextToken();
            }
        }

        SyntaxToken closeBrace = MatchToken(SyntaxKind.CloseBraceToken);
        return new StructDeclarationSyntax(
            structKeyword,
            identifier,
            typeParameters,
            colon,
            bases,
            baseCommas,
            whereClauses,
            openBrace,
            members.ToImmutable(),
            closeBrace);
    }

    private TemplateDeclarationSyntax ParseTemplateDeclaration()
    {
        SyntaxToken templateKeyword = MatchToken(SyntaxKind.TemplateKeyword);
        SyntaxToken identifier = MatchToken(SyntaxKind.IdentifierToken);
        SyntaxToken openBrace = MatchToken(SyntaxKind.OpenBraceToken);
        var members = ImmutableArray.CreateBuilder<TypeMemberDeclarationSyntax>();

        while (Current.Kind is not SyntaxKind.CloseBraceToken and not SyntaxKind.EndOfFileToken)
        {
            if (TryRecoverNestedType()) continue;
            int start = _position;
            var (access, secondaryAccess, @static, threadlocal, @virtual, @override, @abstract, @readonly, @async) = ParseStructMemberModifiers(out SyntaxToken? allocatorField);
            if (AtKeywordCursor)
            {
                Offer("public", "private", "static", "readonly");
                ExcludeUsed(access, @static, @readonly);
            }
            SyntaxToken?[] modifiers = [access, secondaryAccess, @static, threadlocal, @virtual, @override, @abstract, @readonly, @async, allocatorField];

            if (Current.Kind == SyntaxKind.IdentifierToken && Peek(1).Kind == SyntaxKind.OpenParenthesisToken)
            {
                ValidateMemberModifiers("template constructor", modifiers,
                    SyntaxKind.PublicKeyword, SyntaxKind.PrivateKeyword);
                members.Add(ParseTemplateConstructorDeclaration(access, identifier) with
                    { SecondaryAccessModifierToken = secondaryAccess });
            }
            else
            {
                ValidateMemberModifiers("template member", modifiers,
                    SyntaxKind.PublicKeyword, SyntaxKind.PrivateKeyword, SyntaxKind.StaticKeyword,
                    SyntaxKind.ReadonlyKeyword);
                TypeSyntax type = ParseType();
                SyntaxToken? trailingReadonly = ParseCallableOrAccessorReadonlyKeyword();
                if (Current.Kind == SyntaxKind.ThisKeyword)
                {
                    (type, SyntaxToken? indexerReadonly) = FinishAccessorType(
                        type, @readonly, trailingReadonly, "indexer");
                    IndexerDeclarationSyntax indexer = ParseIndexerDeclaration(
                        access, @static, null, null, null, indexerReadonly, type) with
                        { SecondaryAccessModifierToken = secondaryAccess };
                    ReportTemplateAccessorBodies(indexer.Accessors);
                    members.Add(indexer);
                    continue;
                }

                SyntaxToken memberIdentifier = MatchToken(SyntaxKind.IdentifierToken);
                if (Current.Kind == SyntaxKind.OpenParenthesisToken)
                {
                    (type, trailingReadonly) = FinishMethodReturnType(type, @readonly, trailingReadonly);
                    members.Add(ParseTemplateMethodDeclaration(access, @static, trailingReadonly, type, memberIdentifier) with
                        { SecondaryAccessModifierToken = secondaryAccess });
                }
                else if (Current.Kind == SyntaxKind.OpenBraceToken)
                {
                    (type, SyntaxToken? propertyReadonly) = FinishAccessorType(
                        type, @readonly, trailingReadonly, "property");
                    PropertyDeclarationSyntax property = ParsePropertyDeclaration(
                        access, @static, null, null, null, propertyReadonly, type, memberIdentifier) with
                        { SecondaryAccessModifierToken = secondaryAccess };
                    ReportTemplateAccessorBodies(property.Accessors);
                    members.Add(property);
                }
                else
                {
                    Diagnostics.Report(memberIdentifier.Location,
                        "structural templates may contain only method, property, indexer and constructor requirements",
                        DiagnosticIds.InvalidTemplateMember);
                    SyntaxToken? equals = Current.Kind == SyntaxKind.EqualsToken ? NextToken() : null;
                    ExpressionSyntax? initializer = equals is null ? null : ParseExpression();
                    members.Add(new FieldDeclarationSyntax(
                        access, @static, threadlocal, @readonly, type, memberIdentifier, equals, initializer,
                        MatchToken(SyntaxKind.SemicolonToken)) { SecondaryAccessModifierToken = secondaryAccess });
                }
            }

            if (_position == start) NextToken();
        }

        return new TemplateDeclarationSyntax(
            templateKeyword,
            identifier,
            openBrace,
            members.ToImmutable(),
            MatchToken(SyntaxKind.CloseBraceToken));
    }

    private TemplateConstructorDeclarationSyntax ParseTemplateConstructorDeclaration(
        SyntaxToken? accessModifier,
        SyntaxToken templateIdentifier)
    {
        SyntaxToken identifier = MatchToken(SyntaxKind.IdentifierToken);
        if (!string.Equals(identifier.Text, templateIdentifier.Text, StringComparison.Ordinal))
            Diagnostics.Report(identifier.Location,
                $"template constructor must be named '{templateIdentifier.Text}'",
                DiagnosticIds.InvalidTemplateConstructorName);
        SyntaxToken openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
        (ImmutableArray<ParameterSyntax> parameters, ImmutableArray<SyntaxToken> commas) = ParseParameterList();
        SyntaxToken closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        BlockStatementSyntax? body = null;
        SyntaxToken? semicolon = null;
        if (Current.Kind == SyntaxKind.OpenBraceToken)
        {
            Diagnostics.Report(Current.Location, "template constructor requirements cannot have a body",
                DiagnosticIds.TemplateMemberBodyNotAllowed);
            body = ParseBlockStatement();
        }
        else
        {
            semicolon = MatchToken(SyntaxKind.SemicolonToken);
        }

        return new TemplateConstructorDeclarationSyntax(
            accessModifier, identifier, openParenthesis, parameters, commas, closeParenthesis, body, semicolon);
    }

    private MethodDeclarationSyntax ParseTemplateMethodDeclaration(
        SyntaxToken? accessModifier,
        SyntaxToken? @static,
        SyntaxToken? @readonly,
        TypeSyntax returnType,
        SyntaxToken identifier)
    {
        SyntaxToken openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
        (ImmutableArray<ParameterSyntax> parameters, ImmutableArray<SyntaxToken> commas) = ParseParameterList();
        SyntaxToken closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        BlockStatementSyntax? body = null;
        SyntaxToken? semicolon = null;
        if (Current.Kind == SyntaxKind.OpenBraceToken)
        {
            Diagnostics.Report(Current.Location, "template method requirements cannot have a body",
                DiagnosticIds.TemplateMemberBodyNotAllowed);
            body = ParseBlockStatement();
        }
        else
        {
            semicolon = MatchToken(SyntaxKind.SemicolonToken);
        }

        return new MethodDeclarationSyntax(
            accessModifier, @static, null, null, null, @readonly, returnType, identifier,
            openParenthesis, parameters, commas, closeParenthesis, body, semicolon);
    }

    private void ReportTemplateAccessorBodies(IEnumerable<PropertyAccessorDeclarationSyntax> accessors)
    {
        foreach (PropertyAccessorDeclarationSyntax accessor in accessors.Where(accessor => accessor.Body is not null))
            Diagnostics.Report(accessor.Body!.OpenBraceToken.Location,
                "template property and indexer requirements cannot have accessor bodies",
                DiagnosticIds.TemplateMemberBodyNotAllowed);
    }

    private ModuleConstantDeclarationSyntax ParseModuleConstantDeclaration()
    {
        SyntaxToken keyword = MatchToken(SyntaxKind.ConstKeyword);
        TypeSyntax type = ParseType();
        SyntaxToken identifier = MatchToken(SyntaxKind.IdentifierToken);
        SyntaxToken equals = MatchToken(SyntaxKind.EqualsToken);
        ExpressionSyntax initializer = ParseExpression();
        return new ModuleConstantDeclarationSyntax(keyword, type, identifier, equals, initializer, MatchToken(SyntaxKind.SemicolonToken));
    }

    private TypeConstantDeclarationSyntax ParseStructConstantDeclaration()
    {
        SyntaxToken keyword = MatchToken(SyntaxKind.ConstKeyword);
        if (Current.Kind == SyntaxKind.AllocatorKeyword) ReportMisplacedAllocatorModifier();
        TypeSyntax type = ParseType();
        SyntaxToken identifier = MatchToken(SyntaxKind.IdentifierToken);
        SyntaxToken equals = MatchToken(SyntaxKind.EqualsToken);
        ExpressionSyntax initializer = ParseExpression();
        return new TypeConstantDeclarationSyntax(keyword, type, identifier, equals, initializer, MatchToken(SyntaxKind.SemicolonToken));
    }

    private MethodDeclarationSyntax ParseMethodDeclaration(
        SyntaxToken? accessModifier,
        SyntaxToken? @static,
        SyntaxToken? @virtual,
        SyntaxToken? @override,
        SyntaxToken? @abstract,
        SyntaxToken? @readonly,
        TypeSyntax returnType,
        SyntaxToken identifier,
        bool allowTypeParameters = false, bool isAsync = false)
    {
        GenericParameterListSyntax? typeParameters = allowTypeParameters ? ParseGenericParameterList() : null;
        SyntaxToken openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
        (ImmutableArray<ParameterSyntax> parameters, ImmutableArray<SyntaxToken> commas) = ParseParameterList();
        SyntaxToken closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        var constraints = typeParameters is null ? ImmutableArray<WhereClauseSyntax>.Empty : ParseWhereClauses(hasTypeParameters: true);
        BlockStatementSyntax? body = @abstract is null ? ParseCallableBody(isAsync, @static is null) : null;
        SyntaxToken? semicolon = @abstract is null ? null : MatchToken(SyntaxKind.SemicolonToken);
        return new MethodDeclarationSyntax(
            accessModifier,
            @static,
            @virtual,
            @override,
            @abstract,
            @readonly,
            returnType,
            identifier,
            openParenthesis,
            parameters,
            commas,
            closeParenthesis,
            body,
            semicolon) { TypeParameters = typeParameters, WhereClauses = constraints };
    }

    private PropertyDeclarationSyntax ParsePropertyDeclaration(
        SyntaxToken? accessModifier,
        SyntaxToken? @static,
        SyntaxToken? @virtual,
        SyntaxToken? @override,
        SyntaxToken? @abstract,
        SyntaxToken? @readonly,
        TypeSyntax type,
        SyntaxToken identifier)
    {
        SyntaxToken openBrace = MatchToken(SyntaxKind.OpenBraceToken);
        var accessors = ImmutableArray.CreateBuilder<PropertyAccessorDeclarationSyntax>();
        while (Current.Kind is not SyntaxKind.CloseBraceToken and not SyntaxKind.EndOfFileToken)
        {
            SyntaxToken keyword;
            if (AtKeywordCursor) OfferAccessors(accessors);
            if (Current.Kind is SyntaxKind.GetKeyword or SyntaxKind.SetKeyword)
            {
                keyword = NextToken();
            }
            else
            {
                Diagnostics.Report(Current.Location, "expected 'get' or 'set' property accessor",
                    DiagnosticIds.ExpectedAccessor);
                NextToken();
                continue;
            }

            if (Current.Kind == SyntaxKind.SemicolonToken)
            {
                accessors.Add(new PropertyAccessorDeclarationSyntax(keyword, null, NextToken()));
            }
            else
            {
                accessors.Add(new PropertyAccessorDeclarationSyntax(keyword, ParseCallableBody(false, @static is null), null));
            }
        }

        ValidateReadonlyAccessor(@readonly, accessors);
        return new PropertyDeclarationSyntax(
            accessModifier,
            @static,
            @virtual,
            @override,
            @abstract,
            @readonly,
            type,
            identifier,
            openBrace,
            accessors.ToImmutable(),
            MatchToken(SyntaxKind.CloseBraceToken));
    }

    private IndexerDeclarationSyntax ParseIndexerDeclaration(
        SyntaxToken? accessModifier,
        SyntaxToken? @static,
        SyntaxToken? @virtual,
        SyntaxToken? @override,
        SyntaxToken? @abstract,
        SyntaxToken? @readonly,
        TypeSyntax type)
    {
        SyntaxToken thisKeyword = MatchToken(SyntaxKind.ThisKeyword);
        SyntaxToken openBracket = MatchToken(SyntaxKind.OpenBracketToken);
        (ImmutableArray<ParameterSyntax> parameters, ImmutableArray<SyntaxToken> commas) =
            ParseParameterList(SyntaxKind.CloseBracketToken);
        SyntaxToken closeBracket = MatchToken(SyntaxKind.CloseBracketToken);
        SyntaxToken openBrace = MatchToken(SyntaxKind.OpenBraceToken);
        var accessors = ImmutableArray.CreateBuilder<PropertyAccessorDeclarationSyntax>();
        while (Current.Kind is not SyntaxKind.CloseBraceToken and not SyntaxKind.EndOfFileToken)
        {
            if (!ValidateAccessorKeyword(accessors)) continue;
            SyntaxToken keyword = Current.Kind is SyntaxKind.GetKeyword or SyntaxKind.SetKeyword
                ? NextToken()
                : MatchToken(SyntaxKind.GetKeyword);
            if (Current.Kind == SyntaxKind.SemicolonToken)
                accessors.Add(new PropertyAccessorDeclarationSyntax(keyword, null, NextToken()));
            else
                accessors.Add(new PropertyAccessorDeclarationSyntax(keyword, ParseCallableBody(false, @static is null), null));
        }
        ValidateReadonlyAccessor(@readonly, accessors);
        return new IndexerDeclarationSyntax(
            accessModifier,
            @static,
            @virtual,
            @override,
            @abstract,
            @readonly,
            type,
            thisKeyword,
            openBracket,
            parameters,
            commas,
            closeBracket,
            openBrace,
            accessors.ToImmutable(),
            MatchToken(SyntaxKind.CloseBraceToken));
    }

    private ConstructorDeclarationSyntax ParseConstructorDeclaration(SyntaxToken? accessModifier)
    {
        SyntaxToken identifier = MatchToken(SyntaxKind.IdentifierToken);
        SyntaxToken openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
        (ImmutableArray<ParameterSyntax> parameters, ImmutableArray<SyntaxToken> commas) = ParseParameterList();
        SyntaxToken closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        SyntaxToken? colon = null;
        SyntaxToken? baseKeyword = null;
        SyntaxToken? baseOpen = null;
        ImmutableArray<ExpressionSyntax> baseArguments = [];
        ImmutableArray<SyntaxToken> baseCommas = [];
        SyntaxToken? baseClose = null;
        if (Current.Kind == SyntaxKind.ColonToken)
        {
            colon = NextToken();
            if (AtKeywordCursor)
            {
                _keywordsOnly = true;
                Offer("this", "base");
            }
            baseKeyword = Current.Kind is SyntaxKind.BaseKeyword or SyntaxKind.ThisKeyword
                ? NextToken()
                : MatchToken(SyntaxKind.BaseKeyword);
            baseOpen = MatchToken(SyntaxKind.OpenParenthesisToken);
            (baseArguments, baseCommas) = ParseExpressionList(SyntaxKind.CloseParenthesisToken);
            baseClose = MatchToken(SyntaxKind.CloseParenthesisToken);
        }
        BlockStatementSyntax body = ParseCallableBody(false, true);
        return new ConstructorDeclarationSyntax(
            accessModifier,
            identifier,
            openParenthesis,
            parameters,
            commas,
            closeParenthesis,
            colon,
            baseKeyword,
            baseOpen,
            baseArguments,
            baseCommas,
            baseClose,
            body);
    }

    private (SyntaxToken? Colon, ImmutableArray<TypeSyntax> Bases, ImmutableArray<SyntaxToken> Commas) ParseBaseTypeList()
    {
        if (Current.Kind != SyntaxKind.ColonToken)
            return (null, [], []);

        SyntaxToken colon = NextToken();
        var bases = ImmutableArray.CreateBuilder<TypeSyntax>();
        var commas = ImmutableArray.CreateBuilder<SyntaxToken>();
        do
        {
            bases.Add(ParseType(allowArraySuffix: false));
            if (Current.Kind != SyntaxKind.CommaToken)
                break;
            commas.Add(NextToken());
        } while (true);
        return (colon, bases.ToImmutable(), commas.ToImmutable());
    }

    private GenericParameterListSyntax? ParseGenericParameterList()
    {
        if (Current.Kind != SyntaxKind.LessToken) return null;

        SyntaxToken less = NextToken();
        var parameters = ImmutableArray.CreateBuilder<GenericParameterSyntax>();
        var commas = ImmutableArray.CreateBuilder<SyntaxToken>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        do
        {
            SyntaxToken name = MatchToken(SyntaxKind.IdentifierToken);
            parameters.Add(new GenericParameterSyntax(name));
            if (!name.IsMissing && !names.Add(name.Text))
                Diagnostics.Report(name.Location, $"generic parameter '{name.Text}' is already declared",
                    DiagnosticIds.DuplicateGenericParameter);
            if (Current.Kind != SyntaxKind.CommaToken) break;
            commas.Add(NextToken());
        } while (Current.Kind != SyntaxKind.EndOfFileToken);

        return new GenericParameterListSyntax(
            less, parameters.ToImmutable(), commas.ToImmutable(), MatchTypeGreaterToken());
    }

    private ImmutableArray<WhereClauseSyntax> ParseWhereClauses(bool hasTypeParameters = false)
    {
        var clauses = ImmutableArray.CreateBuilder<WhereClauseSyntax>();
        if (AtKeywordCursor && hasTypeParameters) Offer("where");
        while (Current.Kind == SyntaxKind.WhereKeyword)
        {
            SyntaxToken whereKeyword = NextToken();
            SyntaxToken typeParameter = MatchToken(SyntaxKind.IdentifierToken);
            SyntaxToken colon = MatchToken(SyntaxKind.ColonToken);
            var constraints = ImmutableArray.CreateBuilder<GenericConstraintSyntax>();
            var commas = ImmutableArray.CreateBuilder<SyntaxToken>();
            do
            {
                constraints.Add(new GenericConstraintSyntax(ParseType(allowArraySuffix: false)));
                if (Current.Kind != SyntaxKind.CommaToken) break;
                commas.Add(NextToken());
            } while (Current.Kind != SyntaxKind.EndOfFileToken);
            clauses.Add(new WhereClauseSyntax(
                whereKeyword, typeParameter, colon, constraints.ToImmutable(), commas.ToImmutable()));
            if (AtKeywordCursor && hasTypeParameters) Offer("where");
        }
        return clauses.ToImmutable();
    }

    private InterfaceDeclarationSyntax ParseInterfaceDeclaration()
    {
        SyntaxToken keyword = MatchToken(SyntaxKind.InterfaceKeyword);
        SyntaxToken identifier = MatchToken(SyntaxKind.IdentifierToken);
        GenericParameterListSyntax? typeParameters = ParseGenericParameterList();
        (SyntaxToken? colon, ImmutableArray<TypeSyntax> bases, ImmutableArray<SyntaxToken> commas) = ParseBaseTypeList();
        SyntaxToken openBrace = MatchToken(SyntaxKind.OpenBraceToken);
        var methods = ImmutableArray.CreateBuilder<InterfaceMethodDeclarationSyntax>();
        var properties = ImmutableArray.CreateBuilder<InterfacePropertyDeclarationSyntax>();
        var indexers = ImmutableArray.CreateBuilder<InterfaceIndexerDeclarationSyntax>();
        while (Current.Kind is not SyntaxKind.CloseBraceToken and not SyntaxKind.EndOfFileToken)
        {
            if (TryRecoverNestedType()) continue;
            var (access, secondaryAccess, @static, threadlocal, @virtual, @override, @abstract, readonlyKeyword, @async) = ParseStructMemberModifiers(out SyntaxToken? allocatorField);
            if (AtKeywordCursor)
            {
                Offer("readonly", "async");
                ExcludeUsed(readonlyKeyword, @async);
            }
            ValidateMemberModifiers("interface member", [access, secondaryAccess, @static, threadlocal, @virtual, @override, @abstract, readonlyKeyword, @async, allocatorField], SyntaxKind.ReadonlyKeyword, SyntaxKind.AsyncKeyword);
            TypeSyntax returnType = ParseType();
            SyntaxToken? trailingReadonly = ParseCallableOrAccessorReadonlyKeyword();
            if (Current.Kind == SyntaxKind.ThisKeyword)
            {
                ValidateMemberModifiers("interface indexer", [@async]);
                (returnType, SyntaxToken? indexerReadonly) = FinishAccessorType(
                    returnType, readonlyKeyword, trailingReadonly, "indexer");
                SyntaxToken thisKeyword = NextToken();
                SyntaxToken indexOpen = MatchToken(SyntaxKind.OpenBracketToken);
                (ImmutableArray<ParameterSyntax> indexParameters, ImmutableArray<SyntaxToken> indexCommas) =
                    ParseParameterList(SyntaxKind.CloseBracketToken);
                SyntaxToken indexClose = MatchToken(SyntaxKind.CloseBracketToken);
                SyntaxToken accessorOpen = MatchToken(SyntaxKind.OpenBraceToken);
                var indexAccessors = ImmutableArray.CreateBuilder<PropertyAccessorDeclarationSyntax>();
                while (Current.Kind is not SyntaxKind.CloseBraceToken and not SyntaxKind.EndOfFileToken)
                {
                    if (!ValidateAccessorKeyword(indexAccessors)) continue;
                    SyntaxToken accessorKeyword = Current.Kind is SyntaxKind.GetKeyword or SyntaxKind.SetKeyword
                        ? NextToken()
                        : MatchToken(SyntaxKind.GetKeyword);
                    indexAccessors.Add(new PropertyAccessorDeclarationSyntax(
                        accessorKeyword,
                        null,
                        MatchToken(SyntaxKind.SemicolonToken)));
                }
                ValidateReadonlyAccessor(indexerReadonly, indexAccessors);
                indexers.Add(new InterfaceIndexerDeclarationSyntax(
                    indexerReadonly,
                    returnType,
                    thisKeyword,
                    indexOpen,
                    indexParameters,
                    indexCommas,
                    indexClose,
                    accessorOpen,
                    indexAccessors.ToImmutable(),
                    MatchToken(SyntaxKind.CloseBraceToken)));
                continue;
            }
            SyntaxToken name = MatchToken(SyntaxKind.IdentifierToken);
            if (Current.Kind == SyntaxKind.OpenParenthesisToken)
            {
                (returnType, trailingReadonly) = FinishMethodReturnType(returnType, readonlyKeyword, trailingReadonly);
                SyntaxToken open = MatchToken(SyntaxKind.OpenParenthesisToken);
                (ImmutableArray<ParameterSyntax> parameters, ImmutableArray<SyntaxToken> methodCommas) = ParseParameterList();
                SyntaxToken close = MatchToken(SyntaxKind.CloseParenthesisToken);
                SyntaxToken semicolon = MatchToken(SyntaxKind.SemicolonToken);
                methods.Add(new InterfaceMethodDeclarationSyntax(trailingReadonly, returnType, name, open, parameters, methodCommas, close, semicolon) { AsyncKeyword = @async });
            }
            else
            {
                (returnType, SyntaxToken? propertyReadonly) = FinishAccessorType(
                    returnType, readonlyKeyword, trailingReadonly, "property");
                ValidateMemberModifiers("interface property", [@async]);
                SyntaxToken propertyOpen = MatchToken(SyntaxKind.OpenBraceToken);
                var accessors = ImmutableArray.CreateBuilder<PropertyAccessorDeclarationSyntax>();
                while (Current.Kind is not SyntaxKind.CloseBraceToken and not SyntaxKind.EndOfFileToken)
                {
                    if (!ValidateAccessorKeyword(accessors)) continue;
                    SyntaxToken accessorKeyword = Current.Kind is SyntaxKind.GetKeyword or SyntaxKind.SetKeyword
                        ? NextToken()
                        : MatchToken(SyntaxKind.GetKeyword);
                    SyntaxToken semicolon = MatchToken(SyntaxKind.SemicolonToken);
                    accessors.Add(new PropertyAccessorDeclarationSyntax(accessorKeyword, null, semicolon));
                }
                ValidateReadonlyAccessor(propertyReadonly, accessors);
                properties.Add(new InterfacePropertyDeclarationSyntax(
                    propertyReadonly,
                    returnType,
                    name,
                    propertyOpen,
                    accessors.ToImmutable(),
                    MatchToken(SyntaxKind.CloseBraceToken)));
            }
        }
        return new InterfaceDeclarationSyntax(keyword, identifier, typeParameters, colon, bases, commas, openBrace, methods.ToImmutable(), properties.ToImmutable(), indexers.ToImmutable(), MatchToken(SyntaxKind.CloseBraceToken));
    }

    private (SyntaxToken? Access, SyntaxToken? SecondaryAccess, SyntaxToken? Static, SyntaxToken? ThreadLocal, SyntaxToken? Virtual, SyntaxToken? Override, SyntaxToken? Abstract, SyntaxToken? Readonly, SyntaxToken? Async) ParseStructMemberModifiers(out SyntaxToken? allocatorField)
    {
        allocatorField = null;
        SyntaxToken? access = null, secondaryAccess = null, @static = null, threadlocal = null, @virtual = null, @override = null, @abstract = null, @readonly = null, @async = null;
        while (Current.Kind is SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword or SyntaxKind.StaticKeyword or SyntaxKind.ThreadLocalKeyword or SyntaxKind.VirtualKeyword or SyntaxKind.OverrideKeyword or SyntaxKind.AbstractKeyword or SyntaxKind.ReadonlyKeyword or SyntaxKind.AsyncKeyword or SyntaxKind.AllocatorKeyword)
        {
            if (Current.Kind == SyntaxKind.ReadonlyKeyword && @readonly is not null)
                break;
            SyntaxToken modifier = NextToken();
            SyntaxToken? previous = modifier.Kind switch
            {
                SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword =>
                    access is null || secondaryAccess is null && IsProtectedInternalPair(access.Kind, modifier.Kind) ? null : access,
                SyntaxKind.AllocatorKeyword => allocatorField,
                SyntaxKind.AsyncKeyword => @async,
                SyntaxKind.StaticKeyword => @static,
                SyntaxKind.ThreadLocalKeyword => threadlocal,
                SyntaxKind.VirtualKeyword => @virtual,
                SyntaxKind.OverrideKeyword => @override,
                SyntaxKind.AbstractKeyword => @abstract,
                _ => @readonly,
            };
            if (previous is not null)
                Diagnostics.Report(modifier.Location, $"duplicate or conflicting modifier '{modifier.Text}'",
                    DiagnosticIds.DuplicateModifier);
            switch (modifier.Kind)
            {
                case SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword:
                    if (access is null) access = modifier;
                    else if (secondaryAccess is null && IsProtectedInternalPair(access.Kind, modifier.Kind)) secondaryAccess = modifier;
                    break;
                case SyntaxKind.AllocatorKeyword: allocatorField ??= modifier; break;
                case SyntaxKind.AsyncKeyword: @async ??= modifier; break;
                case SyntaxKind.StaticKeyword: @static ??= modifier; break;
                case SyntaxKind.ThreadLocalKeyword: threadlocal ??= modifier; break;
                case SyntaxKind.VirtualKeyword: @virtual ??= modifier; break;
                case SyntaxKind.OverrideKeyword: @override ??= modifier; break;
                case SyntaxKind.AbstractKeyword: @abstract ??= modifier; break;
                case SyntaxKind.ReadonlyKeyword: @readonly ??= modifier; break;
            }
        }
        SyntaxToken[] dispatch = new[] { @virtual, @override, @abstract }.OfType<SyntaxToken>().ToArray();
        foreach (SyntaxToken conflicting in dispatch.Skip(1))
            Diagnostics.Report(conflicting.Location, "virtual, override and abstract modifiers are mutually exclusive",
                DiagnosticIds.ConflictingDispatchModifiers);
        if (@static is not null && dispatch.Length != 0)
            Diagnostics.Report(dispatch[0].Location, "static members cannot be virtual, override or abstract",
                DiagnosticIds.StaticDispatchModifierNotAllowed);
        return (access, secondaryAccess, @static, threadlocal, @virtual, @override, @abstract, @readonly, @async);
    }

    private void ValidateMemberModifiers(string declaration, SyntaxToken?[] modifiers, params SyntaxKind[] allowed)
    {
        foreach (SyntaxToken modifier in modifiers.OfType<SyntaxToken>())
            if (!allowed.Contains(modifier.Kind) &&
                !(allowed.Any(kind => kind is SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword) &&
                  IsAccessibilityModifier(modifier.Kind)))
                Diagnostics.Report(modifier.Location, $"modifier '{modifier.Text}' is not allowed on a {declaration}",
                    modifier.Kind == SyntaxKind.AllocatorKeyword ? DiagnosticIds.InvalidAllocatorField : modifier.Kind == SyntaxKind.ThreadLocalKeyword
                        ? DiagnosticIds.InvalidThreadLocalPlacement
                        : DiagnosticIds.ModifierNotAllowed);
    }

    private void ValidateReadonlyAccessor(SyntaxToken? modifier, IEnumerable<PropertyAccessorDeclarationSyntax> accessors)
    {
        if (modifier is not null && !accessors.Any(accessor => accessor.IsGetter))
            Diagnostics.Report(modifier.Location, "readonly accessor modifier requires a getter",
                DiagnosticIds.ReadonlyAccessorRequiresGetter);
    }

    private bool ValidateAccessorKeyword(ImmutableArray<PropertyAccessorDeclarationSyntax>.Builder accessors)
    {
        if (AtKeywordCursor) OfferAccessors(accessors);
        if (Current.Kind is SyntaxKind.GetKeyword or SyntaxKind.SetKeyword) return true;
        Diagnostics.Report(Current.Location, "expected 'get' or 'set' accessor; accessor modifiers are not supported",
            DiagnosticIds.AccessorModifiersNotSupported);
        NextToken();
        return false;
    }

    private DestructorDeclarationSyntax ParseDestructorDeclaration(SyntaxToken? accessModifier, SyntaxToken? @virtual, SyntaxToken? @override)
    {
        SyntaxToken tilde = MatchToken(SyntaxKind.TildeToken);
        SyntaxToken identifier = MatchToken(SyntaxKind.IdentifierToken);
        SyntaxToken openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
        if (Current.Kind == SyntaxKind.ThisKeyword)
            ParseParameterList(); // Consume invalid parameters and report the misplaced modifier.
        SyntaxToken closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        BlockStatementSyntax body = ParseCallableBody(false, true);
        return new DestructorDeclarationSyntax(
            accessModifier,
            @virtual,
            tilde,
            identifier,
            openParenthesis,
            closeParenthesis,
            body) { OverrideKeyword = @override };
    }

    private NamespaceDeclarationSyntax ParseNamespaceDeclaration()
    {
        SyntaxToken namespaceKeyword = MatchToken(SyntaxKind.NamespaceKeyword);
        var nameParts = ImmutableArray.CreateBuilder<SyntaxToken>();
        var dotTokens = ImmutableArray.CreateBuilder<SyntaxToken>();

        nameParts.Add(MatchToken(SyntaxKind.IdentifierToken));
        while (Current.Kind == SyntaxKind.DotToken)
        {
            dotTokens.Add(NextToken());
            nameParts.Add(MatchToken(SyntaxKind.IdentifierToken));
        }

        SyntaxToken semicolon = MatchToken(SyntaxKind.SemicolonToken);
        return new NamespaceDeclarationSyntax(
            namespaceKeyword,
            nameParts.ToImmutable(),
            dotTokens.ToImmutable(),
            semicolon);
    }

    private FunctionDeclarationSyntax ParseFunctionDeclaration(
        bool namedNamespace, SyntaxToken? initialAccess, SyntaxToken? initialSecondaryAccess)
    {
        SyntaxToken? accessModifier = initialAccess;
        SyntaxToken? secondaryAccessModifier = initialSecondaryAccess;
        SyntaxToken? abiModifier = null, asyncKeyword = null;
        while (Current.Kind is SyntaxKind.AsyncKeyword or SyntaxKind.ExternKeyword or SyntaxKind.ExportKeyword or
               SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword)
        {
            SyntaxToken modifier = NextToken();
            bool duplicate = false;
            if (modifier.Kind == SyntaxKind.AsyncKeyword)
            { duplicate = asyncKeyword is not null; asyncKeyword ??= modifier; }
            else if (modifier.Kind is SyntaxKind.ExternKeyword or SyntaxKind.ExportKeyword)
            { duplicate = abiModifier is not null; abiModifier ??= modifier; }
            else if (accessModifier is null) accessModifier = modifier;
            else if (secondaryAccessModifier is null && IsProtectedInternalPair(accessModifier.Kind, modifier.Kind))
                secondaryAccessModifier = modifier;
            else duplicate = true;
            if (duplicate) Diagnostics.Report(modifier.Location, $"duplicate or conflicting modifier '{modifier.Text}'", DiagnosticIds.DuplicateModifier);
        }
        if (asyncKeyword is not null && abiModifier?.Kind == SyntaxKind.ExternKeyword)
            Diagnostics.Report(asyncKeyword.Location, "async is not allowed on an extern function", DiagnosticIds.ModifierNotAllowed);

        TypeSyntax returnType = ParseType();
        SyntaxToken? methodReadonly = ParseCallableOrAccessorReadonlyKeyword();
        (returnType, methodReadonly) = FinishMethodReturnType(returnType, null, methodReadonly);
        SyntaxToken identifier = MatchToken(SyntaxKind.IdentifierToken);
        GenericParameterListSyntax? typeParameters = ParseGenericParameterList();
        SyntaxToken openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
        int diagnosticsBeforeParameters = Diagnostics.Count;
        (ImmutableArray<ParameterSyntax> parameters, ImmutableArray<SyntaxToken> commaTokens) = ParseParameterList(allowExtension: namedNamespace);
        SyntaxToken closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        bool isExtension = parameters.FirstOrDefault()?.ThisKeyword is not null && Diagnostics.Count == diagnosticsBeforeParameters;
        ImmutableArray<WhereClauseSyntax> whereClauses = ParseWhereClauses(typeParameters is not null);
        BlockStatementSyntax? body = null;
        SyntaxToken? semicolon = null;

        if (abiModifier?.Kind == SyntaxKind.ExternKeyword)
        {
            semicolon = MatchToken(SyntaxKind.SemicolonToken);
        }
        else
        {
            body = ParseCallableBody(asyncKeyword is not null, isInstance: false);
        }

        return new FunctionDeclarationSyntax(
            accessModifier,
            abiModifier,
            returnType,
            identifier,
            typeParameters,
            openParenthesis,
            parameters,
            commaTokens,
            closeParenthesis,
            whereClauses,
            body,
            semicolon) { IsExtension = isExtension, AsyncKeyword = asyncKeyword, ReadonlyKeyword = methodReadonly, SecondaryAccessModifierToken = secondaryAccessModifier };
    }

    private SyntaxToken? ParseCallableOrAccessorReadonlyKeyword()
    {
        if (Current.Kind != SyntaxKind.ReadonlyKeyword) return null;
        if (Peek(1).Kind == SyntaxKind.OperatorKeyword) return NextToken();
        if (Peek(1).Kind == SyntaxKind.ThisKeyword) return NextToken();
        return Peek(1).Kind == SyntaxKind.IdentifierToken &&
               Peek(2).Kind is SyntaxKind.OpenParenthesisToken or SyntaxKind.OpenBraceToken
            ? NextToken()
            : null;
    }

    private (TypeSyntax Type, SyntaxToken? Readonly) FinishAccessorType(
        TypeSyntax type, SyntaxToken? leadingReadonly, SyntaxToken? trailingReadonly, string declaration) =>
        FinishMemberReturnType(type, leadingReadonly, trailingReadonly, declaration,
            preserveLegacyLeadingByValueMember: true);

    private (TypeSyntax Type, SyntaxToken? Readonly) FinishMethodReturnType(
        TypeSyntax type, SyntaxToken? leadingReadonly, SyntaxToken? methodReadonly) =>
        FinishMemberReturnType(type, leadingReadonly, methodReadonly, "method",
            preserveLegacyLeadingByValueMember: false);

    private (TypeSyntax Type, SyntaxToken? Readonly) FinishMemberReturnType(
        TypeSyntax type, SyntaxToken? leadingReadonly, SyntaxToken? memberReadonly, string declaration,
        bool preserveLegacyLeadingByValueMember)
    {
        if (leadingReadonly is not null)
        {
            bool qualifiesType = !preserveLegacyLeadingByValueMember ||
                type.Contains<PointerTypeSyntax>() || type.Contains<ReferenceTypeSyntax>();
            if (qualifiesType)
            {
                if (type.GetQualifier(SyntaxKind.ReadonlyKeyword) is { } duplicate)
                    Diagnostics.Report(duplicate.Location, "duplicate readonly return type qualifier",
                        DiagnosticIds.DuplicateModifier);
                else
                    type = new QualifiedTypeSyntax(type, leadingReadonly);
            }
            else if (type.GetQualifier(SyntaxKind.ReadonlyKeyword) is { } duplicate)
            {
                Diagnostics.Report(duplicate.Location, DuplicateMemberReadonlyMessage(declaration),
                    DiagnosticIds.DuplicateModifier);
                type = type.WithoutQualifier(SyntaxKind.ReadonlyKeyword, TypeQualifierPosition.Prefix);
                memberReadonly ??= leadingReadonly;
            }
            else if (memberReadonly is not null)
            {
                Diagnostics.Report(memberReadonly.Location, DuplicateMemberReadonlyMessage(declaration),
                    DiagnosticIds.DuplicateModifier);
            }
            else
            {
                // Compatibility for the historic `readonly int Value` spelling.
                memberReadonly = leadingReadonly;
            }
        }

        if (type.GetQualifier(SyntaxKind.ReadonlyKeyword, TypeQualifierPosition.Postfix) is { } pointerReadonly)
        {
            // ParseType also serves variables. Only their '*' suffix can qualify
            // a binding; immediately before a method name it qualifies the method.
            if (type.Contains<ReferenceTypeSyntax>() || type.Contains<ArrayTypeSyntax>())
                Diagnostics.Report(pointerReadonly.Location, "return types cannot have a readonly pointer binding",
                    DiagnosticIds.ReadonlyReturnBindingNotAllowed);
            else if (memberReadonly is not null)
                Diagnostics.Report(memberReadonly.Location, DuplicateMemberReadonlyMessage(declaration),
                    DiagnosticIds.DuplicateModifier);
            else
                memberReadonly = pointerReadonly;
            type = type.WithoutQualifier(SyntaxKind.ReadonlyKeyword, TypeQualifierPosition.Postfix);
        }

        return (type, memberReadonly);
    }

    private static string DuplicateMemberReadonlyMessage(string declaration) => declaration == "method"
        ? "duplicate readonly method qualifier"
        : $"duplicate readonly {declaration} modifier";

    private (SyntaxToken? Access, SyntaxToken? SecondaryAccess) ParseAccessibilityModifiers()
    {
        SyntaxToken? access = null;
        SyntaxToken? secondary = null;
        while (IsAccessibilityModifier(Current.Kind))
        {
            SyntaxToken modifier = NextToken();
            if (access is null)
                access = modifier;
            else if (secondary is null && IsProtectedInternalPair(access.Kind, modifier.Kind))
                secondary = modifier;
            else
                Diagnostics.Report(modifier.Location, $"duplicate or conflicting modifier '{modifier.Text}'",
                    DiagnosticIds.DuplicateModifier);
        }
        return (access, secondary);
    }

    private static bool IsAccessibilityModifier(SyntaxKind kind) => kind is
        SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or
        SyntaxKind.ProtectedKeyword;

    private static bool IsProtectedInternalPair(SyntaxKind first, SyntaxKind second) =>
        first is SyntaxKind.ProtectedKeyword && second is SyntaxKind.InternalKeyword ||
        first is SyntaxKind.InternalKeyword && second is SyntaxKind.ProtectedKeyword;

    private (ImmutableArray<ParameterSyntax> Parameters, ImmutableArray<SyntaxToken> Commas) ParseParameterList(
        SyntaxKind closeTokenKind = SyntaxKind.CloseParenthesisToken, bool allowExtension = false)
    {
        var parameters = ImmutableArray.CreateBuilder<ParameterSyntax>();
        var commaTokens = ImmutableArray.CreateBuilder<SyntaxToken>();

        bool seenThis = false;
        while (Current.Kind != closeTokenKind && Current.Kind != SyntaxKind.EndOfFileToken)
        {
            if (AtKeywordCursor && allowExtension && parameters.Count == 0 && !seenThis) Offer("this");
            SyntaxToken? receiver = null;
            while (Current.Kind == SyntaxKind.ThisKeyword)
            {
                SyntaxToken modifier = NextToken();
                if (seenThis)
                    Diagnostics.Report(modifier.Location, "duplicate 'this' parameter modifier", DiagnosticIds.DuplicateModifier);
                else if (parameters.Count != 0 || !allowExtension)
                    Diagnostics.Report(modifier.Location, allowExtension
                        ? "'this' must modify the first parameter"
                        : "extension functions must be declared as free functions within a named namespace",
                        DiagnosticIds.ModifierNotAllowed);
                seenThis = true;
                receiver ??= modifier;
            }
            parameters.Add(ParseParameter() with { ThisKeyword = receiver });
            if (Current.Kind != SyntaxKind.CommaToken)
            {
                break;
            }

            commaTokens.Add(NextToken());
        }

        return (parameters.ToImmutable(), commaTokens.ToImmutable());
    }

    private ParameterSyntax ParseParameter()
    {
        if (Current.Kind == SyntaxKind.AllocatorKeyword) ReportMisplacedAllocatorModifier();
        TypeSyntax type = ParseType();
        SyntaxToken identifier = Current.Kind == SyntaxKind.AllocatorKeyword
            ? NextToken() with { Kind = SyntaxKind.IdentifierToken } : MatchToken(SyntaxKind.IdentifierToken);
        return new ParameterSyntax(type, identifier);
    }

    private TypeSyntax ParseType(bool allowArraySuffix = true, bool allowInference = false)
    {
        if (AtKeywordCursor) OfferTypes(allowInference);
        SyntaxToken? readonlyKeyword = Current.Kind == SyntaxKind.ReadonlyKeyword ? NextToken() : null;
        SyntaxToken? constKeyword = Current.Kind == SyntaxKind.ConstKeyword ? NextToken() : null;
        if (AtKeywordCursor)
        {
            OfferTypeNames();
            ExcludeUsed(readonlyKeyword, constKeyword);
        }
        if (Current.Kind == SyntaxKind.VarKeyword)
        {
            SyntaxToken keyword = NextToken();
            if (!allowInference || Current.Kind != SyntaxKind.IdentifierToken)
                Diagnostics.Report(keyword.Location,
                    "'var' is only valid in local variable declarations; it is not a type",
                    DiagnosticIds.InvalidVarContext);
            TypeSyntax inferred = new InferredTypeSyntax(keyword);
            if (constKeyword is not null) inferred = new QualifiedTypeSyntax(inferred, constKeyword);
            if (readonlyKeyword is not null) inferred = new QualifiedTypeSyntax(inferred, readonlyKeyword);
            return inferred;
        }
        if (Current.Kind == SyntaxKind.FunctionKeyword)
        {
            SyntaxToken functionKeyword = NextToken();
            TypeSyntax returnType = ParseType(allowArraySuffix: false);
            SyntaxToken openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
            var parameterTypes = ImmutableArray.CreateBuilder<TypeSyntax>();
            var commaTokens = ImmutableArray.CreateBuilder<SyntaxToken>();
            while (Current.Kind is not (SyntaxKind.CloseParenthesisToken or SyntaxKind.EndOfFileToken))
            {
                parameterTypes.Add(ParseType());
                if (Current.Kind != SyntaxKind.CommaToken) break;
                commaTokens.Add(NextToken());
            }
            SyntaxToken closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
            TypeSyntax functionPointer = Current.Kind == SyntaxKind.StarToken
                ? new FunctionPointerTypeSyntax(functionKeyword, returnType, openParenthesis,
                    parameterTypes.ToImmutable(), commaTokens.ToImmutable(), closeParenthesis, NextToken())
                : new FunctionValueTypeSyntax(functionKeyword, returnType, openParenthesis,
                    parameterTypes.ToImmutable(), commaTokens.ToImmutable(), closeParenthesis);
            if (allowArraySuffix)
                functionPointer = ParseArrayTypeSuffixes(functionPointer, allocation: false);
            if (constKeyword is not null) functionPointer = new QualifiedTypeSyntax(functionPointer, constKeyword);
            if (readonlyKeyword is not null) functionPointer = new QualifiedTypeSyntax(functionPointer, readonlyKeyword);
            return functionPointer;
        }
        var nameParts = ImmutableArray.CreateBuilder<SyntaxToken>();
        var dotTokens = ImmutableArray.CreateBuilder<SyntaxToken>();
        SyntaxToken firstName = SyntaxFacts.IsTypeName(Current.Kind)
            ? NextToken() : MatchToken(SyntaxKind.IdentifierToken);
        nameParts.Add(firstName);
        if (firstName.Kind == SyntaxKind.IdentifierToken)
        {
            while (Current.Kind == SyntaxKind.DotToken)
            {
                dotTokens.Add(NextToken());
                nameParts.Add(MatchToken(SyntaxKind.IdentifierToken));
            }
        }

        TypeArgumentListSyntax? arguments = Current.Kind == SyntaxKind.LessToken ? ParseTypeArgumentList() : null;
        TypeSyntax type = new NamedTypeSyntax(nameParts.ToImmutable(), dotTokens.ToImmutable(), arguments);
        while (Current.Kind == SyntaxKind.StarToken)
            type = new PointerTypeSyntax(type, NextToken());
        if (type is PointerTypeSyntax && Current.Kind == SyntaxKind.ReadonlyKeyword)
            type = new QualifiedTypeSyntax(type, NextToken(), TypeQualifierPosition.Postfix);
        if (Current.Kind == SyntaxKind.AmpersandToken)
            type = new ReferenceTypeSyntax(type, NextToken());
        if (allowArraySuffix)
            type = ParseArrayTypeSuffixes(type, allocation: false);
        if (type is ArrayTypeSyntax && Current.Kind == SyntaxKind.AmpersandToken)
            type = new ReferenceTypeSyntax(type, NextToken());
        if (constKeyword is not null) type = new QualifiedTypeSyntax(type, constKeyword);
        if (readonlyKeyword is not null) type = new QualifiedTypeSyntax(type, readonlyKeyword);
        return type;
    }

    private TypeSyntax ParseArrayTypeSuffixes(TypeSyntax type, bool allocation)
    {
        var suffixes = new List<(SyntaxToken Open, ImmutableArray<SyntaxToken> Commas, SyntaxToken Close)>();
        while (Current.Kind == SyntaxKind.OpenBracketToken &&
               (!allocation || Peek(1).Kind is SyntaxKind.CommaToken or SyntaxKind.CloseBracketToken))
        {
            SyntaxToken open = NextToken();
            var commas = ImmutableArray.CreateBuilder<SyntaxToken>();
            while (Current.Kind == SyntaxKind.CommaToken) commas.Add(NextToken());
            if (Current.Kind != SyntaxKind.CloseBracketToken)
            {
                Diagnostics.Report(Current.Location,
                    "fixed-size array type syntax is not supported; use 'T[]' and initialize it with 'T[n]' or 'new T[n]'",
                    DiagnosticIds.FixedSizeArrayTypeNotSupported);
                while (Current.Kind is not (SyntaxKind.CloseBracketToken or SyntaxKind.EndOfFileToken or
                       SyntaxKind.SemicolonToken or SyntaxKind.CloseBraceToken or SyntaxKind.CloseParenthesisToken))
                    NextToken();
            }
            suffixes.Add((open, commas.ToImmutable(), MatchToken(SyntaxKind.CloseBracketToken)));
        }
        for (int index = suffixes.Count - 1; index >= 0; index--)
        {
            var suffix = suffixes[index];
            type = new ArrayTypeSyntax(type, suffix.Open, suffix.Commas, suffix.Close);
        }
        return type;
    }

    // Reusable type grammar. Expression shifts retain their original lexer tokens.
    private TypeArgumentListSyntax ParseTypeArgumentList()
    {
        SyntaxToken less = MatchToken(SyntaxKind.LessToken);
        var arguments = ImmutableArray.CreateBuilder<TypeSyntax>();
        var commas = ImmutableArray.CreateBuilder<SyntaxToken>();
        do
        {
            int start = _position;
            arguments.Add(ParseType());
            if (Current.Kind != SyntaxKind.CommaToken) break;
            commas.Add(NextToken());
            if (_position == start) break;
        } while (Current.Kind != SyntaxKind.EndOfFileToken);
        return new TypeArgumentListSyntax(less, arguments.ToImmutable(), commas.ToImmutable(), MatchTypeGreaterToken());
    }

    private SyntaxToken MatchTypeGreaterToken()
    {
        if (Current.Kind is SyntaxKind.GreaterGreaterToken or SyntaxKind.GreaterGreaterEqualsToken or SyntaxKind.GreaterOrEqualsToken)
        {
            SyntaxToken token = Current;
            SyntaxKind remainder = token.Kind switch
            {
                SyntaxKind.GreaterGreaterToken => SyntaxKind.GreaterToken,
                SyntaxKind.GreaterGreaterEqualsToken => SyntaxKind.GreaterOrEqualsToken,
                _ => SyntaxKind.EqualsToken,
            };
            _tokens[_position] = new SyntaxToken(SyntaxKind.GreaterToken,
                new TextLocation(token.Location.Source, new TextSpan(token.Location.Span.Start, 1)), ">");
            _tokens.Insert(_position + 1, new SyntaxToken(remainder,
                new TextLocation(token.Location.Source, new TextSpan(token.Location.Span.Start + 1, token.Text.Length - 1)),
                token.Text[1..]));
        }
        return MatchToken(SyntaxKind.GreaterToken);
    }

    private BlockStatementSyntax ParseBlockStatement()
    {
        SyntaxToken openBrace = MatchToken(SyntaxKind.OpenBraceToken);
        var statements = ImmutableArray.CreateBuilder<StatementSyntax>();

        while (!AtEndOfStatementBlock())
        {
            int start = _position;
            statements.Add(ParseStatement());

            if (_position == start)
            {
                NextToken();
            }
        }

        SyntaxToken closeBrace = MatchToken(SyntaxKind.CloseBraceToken);
        return new BlockStatementSyntax(openBrace, statements.ToImmutable(), closeBrace);
    }

    private bool AtEndOfStatementBlock() =>
        Current.Kind is SyntaxKind.CloseBraceToken or SyntaxKind.EndOfFileToken || StartsEnclosingDeclaration();

    // These forms cannot start a local statement. Leave the tokens for the enclosing
    // declaration parser; MatchToken records the missing brace at the actual boundary.
    private bool StartsEnclosingDeclaration()
    {
        if (IsAccessibilityModifier(Current.Kind) || Current.Kind is SyntaxKind.ExternKeyword or SyntaxKind.ExportKeyword or
            SyntaxKind.StructKeyword or SyntaxKind.EnumKeyword or SyntaxKind.InterfaceKeyword or SyntaxKind.TemplateKeyword)
            return true;
        int offset = Current.Kind is SyntaxKind.ConstKeyword or SyntaxKind.ReadonlyKeyword or SyntaxKind.AsyncKeyword ? 1 : 0;
        if (!TryScanDeclarationType(ref offset, out bool continuedAfterDot) || continuedAfterDot) return false;
        offset = FunctionParameterListOffset(offset + 1);
        if (offset < 0) return false;

        // A pointer return type and a product such as a * f() have the same
        // prefix. Require a declaration continuation before leaving the block.
        int depth = 0;
        do
        {
            SyntaxKind kind = Peek(offset++).Kind;
            if (kind == SyntaxKind.OpenParenthesisToken) depth++;
            else if (kind == SyntaxKind.CloseParenthesisToken) depth--;
            else if (kind is SyntaxKind.EndOfFileToken or SyntaxKind.SemicolonToken or
                SyntaxKind.OpenBraceToken or SyntaxKind.CloseBraceToken) return false;
        } while (depth > 0);
        return Peek(offset).Kind is SyntaxKind.OpenBraceToken or SyntaxKind.WhereKeyword;
    }

    private int FunctionParameterListOffset(int offset)
    {
        if (Peek(offset).Kind == SyntaxKind.LessToken)
        {
            do
            {
                offset++;
                if (Peek(offset++).Kind != SyntaxKind.IdentifierToken) return -1;
            } while (Peek(offset).Kind == SyntaxKind.CommaToken);
            if (Peek(offset++).Kind != SyntaxKind.GreaterToken) return -1;
        }
        return Peek(offset).Kind == SyntaxKind.OpenParenthesisToken ? offset : -1;
    }

    private void ReportMisplacedAllocatorModifier() => Diagnostics.Report(NextToken().Location,
        "the allocator modifier is only allowed on instance fields", DiagnosticIds.InvalidAllocatorField);

    private void RejectLocalAllocatorModifier()
    {
        if (Current.Kind == SyntaxKind.AllocatorKeyword && (SyntaxFacts.IsTypeName(Peek(1).Kind) ||
            Peek(1).Kind is SyntaxKind.ConstKeyword or SyntaxKind.ReadonlyKeyword or SyntaxKind.VarKeyword))
            ReportMisplacedAllocatorModifier();
    }

    private StatementSyntax ParseStatement()
    {
        if (AtKeywordCursor)
        {
            Offer("using", "return", "if", "while", "do", "for", "try", "throw", "switch");
            OfferTypes(allowInference: true);
            OfferExpression();
            if (_loopDepth > 0) Offer("continue");
            if (_loopDepth > 0 || _switchDepth > 0) Offer("break");
        }
        RejectLocalAllocatorModifier();
        if (Current.Kind == SyntaxKind.ThreadLocalKeyword ||
            Current.Kind == SyntaxKind.StaticKeyword && Peek(1).Kind == SyntaxKind.ThreadLocalKeyword)
        {
            if (Current.Kind == SyntaxKind.StaticKeyword) NextToken();
            SyntaxToken threadlocal = NextToken();
            Diagnostics.Report(threadlocal.Location,
                "threadlocal is allowed only on static fields",
                DiagnosticIds.InvalidThreadLocalPlacement);
        }
        if (Current.Kind == SyntaxKind.SwitchKeyword) return ParseSwitchStatement();
        if (Current.Kind == SyntaxKind.TryKeyword) return ParseTryStatement();
        if (Current.Kind == SyntaxKind.ThrowKeyword) return ParseThrowStatement();
        if (Current.Kind == SyntaxKind.OpenBraceToken)
        {
            return ParseBlockStatement();
        }

        if (Current.Kind == SyntaxKind.ReturnKeyword)
        {
            return ParseReturnStatement();
        }

        if (Current.Kind == SyntaxKind.IfKeyword)
        {
            return ParseIfStatement();
        }

        if (Current.Kind == SyntaxKind.WhileKeyword)
        {
            return ParseWhileStatement();
        }

        if (Current.Kind == SyntaxKind.DoKeyword)
        {
            return ParseDoWhileStatement();
        }

        if (Current.Kind == SyntaxKind.ForKeyword)
        {
            return ParseForStatement();
        }

        if (Current.Kind == SyntaxKind.BreakKeyword)
        {
            return ParseBreakStatement();
        }

        if (Current.Kind == SyntaxKind.ContinueKeyword)
        {
            return ParseContinueStatement();
        }

        if (Current.Kind == SyntaxKind.UsingKeyword || IsVariableDeclaration())
        {
            return ParseVariableDeclarationStatement();
        }

        return ParseExpressionStatement();
    }

    private TryStatementSyntax ParseTryStatement()
    {
        SyntaxToken tryKeyword = MatchToken(SyntaxKind.TryKeyword);
        BlockStatementSyntax body = ParseBlockStatement();
        var catches = ImmutableArray.CreateBuilder<CatchClauseSyntax>();
        if (AtKeywordCursor)
        {
            Offer("catch", "finally");
            throw new CursorReached();
        }
        while (Current.Kind == SyntaxKind.CatchKeyword)
        {
            SyntaxToken catchKeyword = NextToken();
            SyntaxToken openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
            TypeSyntax? type = null;
            SyntaxToken? identifier = null;
            ImmutableArray<SyntaxToken> ellipsis = [];
            if (Current.Kind == SyntaxKind.DotToken)
            {
                ellipsis = [MatchToken(SyntaxKind.DotToken), MatchToken(SyntaxKind.DotToken),
                    MatchToken(SyntaxKind.DotToken)];
            }
            else
            {
                type = ParseType();
                identifier = MatchToken(SyntaxKind.IdentifierToken);
            }
            SyntaxToken closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
            BlockStatementSyntax catchBody = ParseBlockStatement();
            catches.Add(new CatchClauseSyntax(catchKeyword, openParenthesis, type, identifier,
                ellipsis, closeParenthesis, catchBody));
            if (AtKeywordCursor) Offer("catch", "finally");
        }

        SyntaxToken? finallyKeyword = null;
        BlockStatementSyntax? finallyBody = null;
        if (Current.Kind == SyntaxKind.FinallyKeyword)
        {
            finallyKeyword = NextToken();
            finallyBody = ParseBlockStatement();
        }
        if (catches.Count == 0 && finallyBody is null)
            Diagnostics.Report(tryKeyword.Location,
                "a 'try' statement requires at least one 'catch' or 'finally' clause",
                DiagnosticIds.TryRequiresHandler);
        return new TryStatementSyntax(tryKeyword, body, catches.ToImmutable(), finallyKeyword, finallyBody);
    }

    private ThrowStatementSyntax ParseThrowStatement()
    {
        SyntaxToken keyword = MatchToken(SyntaxKind.ThrowKeyword);
        ExpressionSyntax? expression = Current.Kind == SyntaxKind.SemicolonToken ? null : ParseExpression();
        SyntaxToken semicolon = MatchToken(SyntaxKind.SemicolonToken);
        return new ThrowStatementSyntax(keyword, expression, semicolon);
    }

    private SwitchStatementSyntax ParseSwitchStatement()
    {
        SyntaxToken keyword = NextToken();
        MatchToken(SyntaxKind.OpenParenthesisToken);
        ExpressionSyntax expression = ParseExpression();
        MatchToken(SyntaxKind.CloseParenthesisToken);
        SyntaxToken openBrace = MatchToken(SyntaxKind.OpenBraceToken);
        var sections = ImmutableArray.CreateBuilder<SwitchSectionSyntax>();
        _switchDepth++;
        while (!AtEndOfStatementBlock())
        {
            int start = _position;
            if (AtKeywordCursor) Offer("case", "default");
            SyntaxToken label = Current.Kind == SyntaxKind.DefaultKeyword ? NextToken() : MatchToken(SyntaxKind.CaseKeyword);
            ExpressionSyntax? value = label.Kind == SyntaxKind.DefaultKeyword ? null : ParseExpression(allowTrailingColon: true);
            MatchToken(SyntaxKind.ColonToken);
            var statements = ImmutableArray.CreateBuilder<StatementSyntax>();
            while (Current.Kind is not SyntaxKind.CaseKeyword and not SyntaxKind.DefaultKeyword && !AtEndOfStatementBlock())
            {
                int statementStart = _position;
                if (AtKeywordCursor) Offer("case", "default");
                statements.Add(ParseStatement());
                if (_position == statementStart) NextToken();
            }
            sections.Add(new SwitchSectionSyntax(label, value, statements.ToImmutable()));
            if (_position == start) NextToken();
        }
        SyntaxToken closeBrace = MatchToken(SyntaxKind.CloseBraceToken);
        _switchDepth--;
        return new SwitchStatementSyntax(keyword, expression, sections.ToImmutable())
        {
            OpenBraceToken = openBrace,
            CloseBraceToken = closeBrace,
        };
    }

    private ReturnStatementSyntax ParseReturnStatement()
    {
        SyntaxToken returnKeyword = MatchToken(SyntaxKind.ReturnKeyword);
        ExpressionSyntax? expression = Current.Kind == SyntaxKind.SemicolonToken
            ? null
            : ParseExpression();
        SyntaxToken semicolon = MatchToken(SyntaxKind.SemicolonToken);
        return new ReturnStatementSyntax(returnKeyword, expression, semicolon);
    }

    private IfStatementSyntax ParseIfStatement()
    {
        SyntaxToken ifKeyword = MatchToken(SyntaxKind.IfKeyword);
        SyntaxToken openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
        ExpressionSyntax condition = ParseExpression();
        SyntaxToken closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        StatementSyntax thenStatement = ParseStatement();
        SyntaxToken? elseKeyword = null;
        StatementSyntax? elseStatement = null;

        if (AtKeywordCursor) Offer("else");
        if (Current.Kind == SyntaxKind.ElseKeyword)
        {
            elseKeyword = NextToken();
            elseStatement = ParseStatement();
        }

        return new IfStatementSyntax(
            ifKeyword,
            openParenthesis,
            condition,
            closeParenthesis,
            thenStatement,
            elseKeyword,
            elseStatement);
    }

    private WhileStatementSyntax ParseWhileStatement()
    {
        SyntaxToken whileKeyword = MatchToken(SyntaxKind.WhileKeyword);
        SyntaxToken openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
        ExpressionSyntax condition = ParseExpression();
        SyntaxToken closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        StatementSyntax body = ParseLoopBody();
        return new WhileStatementSyntax(whileKeyword, openParenthesis, condition, closeParenthesis, body);
    }

    private DoWhileStatementSyntax ParseDoWhileStatement()
    {
        SyntaxToken doKeyword = MatchToken(SyntaxKind.DoKeyword);
        StatementSyntax body = ParseLoopBody();
        SyntaxToken whileKeyword = MatchToken(SyntaxKind.WhileKeyword);
        SyntaxToken openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
        ExpressionSyntax condition = ParseExpression();
        SyntaxToken closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        SyntaxToken semicolon = MatchToken(SyntaxKind.SemicolonToken);
        return new DoWhileStatementSyntax(doKeyword, body, whileKeyword, openParenthesis, condition, closeParenthesis, semicolon);
    }

    private ForStatementSyntax ParseForStatement()
    {
        SyntaxToken forKeyword = MatchToken(SyntaxKind.ForKeyword);
        SyntaxToken openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
        if (AtKeywordCursor) OfferTypes(allowInference: true);
        RejectLocalAllocatorModifier();
        StatementSyntax? initializer = null;
        SyntaxToken firstSemicolon;

        if (Current.Kind == SyntaxKind.SemicolonToken)
        {
            firstSemicolon = NextToken();
        }
        else if (IsVariableDeclaration())
        {
            var declaration = ParseVariableDeclarationStatement();
            initializer = declaration;
            firstSemicolon = declaration.SemicolonToken;
        }
        else
        {
            ExpressionSyntax expression = ParseExpression();
            firstSemicolon = MatchToken(SyntaxKind.SemicolonToken);
            initializer = new ExpressionStatementSyntax(expression, firstSemicolon);
        }

        ExpressionSyntax? condition = Current.Kind == SyntaxKind.SemicolonToken
            ? null
            : ParseExpression();
        SyntaxToken secondSemicolon = MatchToken(SyntaxKind.SemicolonToken);
        ExpressionSyntax? increment = Current.Kind == SyntaxKind.CloseParenthesisToken
            ? null
            : ParseExpression();
        SyntaxToken closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        StatementSyntax body = ParseLoopBody();

        return new ForStatementSyntax(
            forKeyword,
            openParenthesis,
            initializer,
            firstSemicolon,
            condition,
            secondSemicolon,
            increment,
            closeParenthesis,
            body);
    }

    private BreakStatementSyntax ParseBreakStatement()
    {
        SyntaxToken keyword = MatchToken(SyntaxKind.BreakKeyword);
        SyntaxToken semicolon = MatchToken(SyntaxKind.SemicolonToken);
        return new BreakStatementSyntax(keyword, semicolon);
    }

    private ContinueStatementSyntax ParseContinueStatement()
    {
        SyntaxToken keyword = MatchToken(SyntaxKind.ContinueKeyword);
        SyntaxToken semicolon = MatchToken(SyntaxKind.SemicolonToken);
        return new ContinueStatementSyntax(keyword, semicolon);
    }

    private VariableDeclarationStatementSyntax ParseVariableDeclarationStatement()
    {
        SyntaxToken? usingKeyword = Current.Kind == SyntaxKind.UsingKeyword ? NextToken() : null;
        TypeSyntax type = ParseType(allowInference: true);
        SyntaxToken identifier = MatchToken(SyntaxKind.IdentifierToken);
        SyntaxToken? equals = null;
        ExpressionSyntax? initializer = null;

        if (Current.Kind == SyntaxKind.EqualsToken)
        {
            equals = NextToken();
            initializer = ParseExpression();
        }

        SyntaxToken semicolon = MatchToken(SyntaxKind.SemicolonToken);
        return new VariableDeclarationStatementSyntax(type, identifier, equals, initializer, semicolon) { UsingKeyword = usingKeyword };
    }

    private ExpressionStatementSyntax ParseExpressionStatement()
    {
        ExpressionSyntax expression = ParseExpression();
        SyntaxToken semicolon = MatchToken(SyntaxKind.SemicolonToken);
        return new ExpressionStatementSyntax(expression, semicolon);
    }

    private ExpressionSyntax ParseExpression(bool allowTrailingColon = false) =>
        ParseSwapExpression(allowTrailingColon);

    private ExpressionSyntax ParseSwapExpression(bool allowTrailingColon)
    {
        ExpressionSyntax left = ParseCompareExchangeExpression(allowTrailingColon);
        if (Current.Kind != SyntaxKind.SwapToken) return left;
        SyntaxToken operatorToken = NextToken();
        ExpressionSyntax right = ParseCompareExchangeExpression(allowTrailingColon);
        return new SwapExpressionSyntax(left, operatorToken, right);
    }

    private ExpressionSyntax ParseCompareExchangeExpression(bool allowTrailingColon)
    {
        ExpressionSyntax target = ParseAssignmentExpression();
        if (Current.Kind != SyntaxKind.ColonToken ||
            allowTrailingColon && !HasCompareExchangeArrowAhead())
            return target;

        SyntaxToken colon = NextToken();
        ExpressionSyntax expected = ParseAssignmentExpression();
        SyntaxToken arrow;
        if (Current.Kind == SyntaxKind.CompareExchangeArrowToken)
        {
            arrow = NextToken();
        }
        else if (Current.Kind == SyntaxKind.ArrowToken)
        {
            Diagnostics.Report(Current.Location,
                "compare-exchange uses '-->' after the expected value",
                DiagnosticIds.MalformedCompareExchange);
            arrow = NextToken();
        }
        else
        {
            Diagnostics.Report(Current.Location,
                "compare-exchange requires '-->' followed by the desired value",
                DiagnosticIds.MalformedCompareExchange);
            arrow = MatchToken(SyntaxKind.CompareExchangeArrowToken);
        }

        ExpressionSyntax desired = ParseAssignmentExpression();
        if (Current.Kind == SyntaxKind.ColonToken && HasCompareExchangeArrowAhead())
        {
            Diagnostics.Report(Current.Location,
                "compare-exchange expressions cannot be chained; parenthesize a separate expression",
                DiagnosticIds.ChainedCompareExchange);
            SkipChainedCompareExchangeTail();
        }

        return new CompareExchangeExpressionSyntax(target, colon, expected, arrow, desired);
    }

    private bool HasCompareExchangeArrowAhead()
    {
        int parenthesisDepth = 0;
        int bracketDepth = 0;
        int braceDepth = 0;
        for (int offset = 1; ; offset++)
        {
            SyntaxKind kind = Peek(offset).Kind;
            switch (kind)
            {
                case SyntaxKind.OpenParenthesisToken: parenthesisDepth++; continue;
                case SyntaxKind.CloseParenthesisToken when parenthesisDepth > 0: parenthesisDepth--; continue;
                case SyntaxKind.OpenBracketToken: bracketDepth++; continue;
                case SyntaxKind.CloseBracketToken when bracketDepth > 0: bracketDepth--; continue;
                case SyntaxKind.OpenBraceToken: braceDepth++; continue;
                case SyntaxKind.CloseBraceToken when braceDepth > 0: braceDepth--; continue;
            }

            if (parenthesisDepth != 0 || bracketDepth != 0 || braceDepth != 0) continue;
            // '->' is ordinary pointer member access in the statement after
            // a case label. Only the unambiguous '-->' belongs to CAS.
            if (kind == SyntaxKind.CompareExchangeArrowToken) return true;
            if (kind is SyntaxKind.ColonToken or SyntaxKind.SemicolonToken or SyntaxKind.CommaToken or
                SyntaxKind.CloseParenthesisToken or SyntaxKind.CloseBracketToken or SyntaxKind.CloseBraceToken or
                SyntaxKind.CaseKeyword or SyntaxKind.DefaultKeyword or SyntaxKind.EndOfFileToken)
                return false;
        }
    }

    private void SkipChainedCompareExchangeTail()
    {
        NextToken();
        ParseAssignmentExpression();
        if (Current.Kind is SyntaxKind.CompareExchangeArrowToken or SyntaxKind.ArrowToken)
            NextToken();
        ParseAssignmentExpression();
    }

    private ExpressionSyntax ParseAssignmentExpression()
    {
        ExpressionSyntax left = ParseBinaryExpression();

        if (!SyntaxFacts.IsAssignmentOperator(Current.Kind))
        {
            return left;
        }

        SyntaxToken operatorToken = NextToken();
        ExpressionSyntax right = ParseAssignmentExpression();
        return new AssignmentExpressionSyntax(left, operatorToken, right);
    }

    private ExpressionSyntax ParseBinaryExpression(int parentPrecedence = 0)
    {
        if (AtKeywordCursor) OfferExpression();
        ExpressionSyntax left;
        int unaryPrecedence = SyntaxFacts.GetUnaryOperatorPrecedence(Current.Kind);

        if (Current.Kind == SyntaxKind.AwaitKeyword && 12 >= parentPrecedence)
        {
            SyntaxToken keyword = NextToken();
            left = new AwaitExpressionSyntax(keyword, ParseBinaryExpression(12));
        }
        else if (Current.Kind == SyntaxKind.MoveKeyword && 12 >= parentPrecedence)
        {
            SyntaxToken moveKeyword = NextToken();
            ExpressionSyntax operand = ParseBinaryExpression(12);
            left = new MoveExpressionSyntax(moveKeyword, operand);
        }
        else if (Current.Kind == SyntaxKind.LockKeyword && 12 >= parentPrecedence)
        {
            SyntaxToken lockKeyword = NextToken();
            ExpressionSyntax operand = ParseBinaryExpression(12);
            left = new LockExpressionSyntax(lockKeyword, operand);
        }
        else if (unaryPrecedence != 0 && unaryPrecedence >= parentPrecedence)
        {
            SyntaxToken operatorToken = NextToken();
            ExpressionSyntax operand = ParseBinaryExpression(unaryPrecedence);
            left = new UnaryExpressionSyntax(operatorToken, operand);
        }
        else
        {
            left = ParsePostfixExpression();
        }

        while (true)
        {
            int precedence = SyntaxFacts.GetBinaryOperatorPrecedence(Current.Kind);
            if (precedence == 0 || precedence <= parentPrecedence)
            {
                break;
            }

            SyntaxToken operatorToken = NextToken();
            ExpressionSyntax right = ParseBinaryExpression(precedence);
            left = new BinaryExpressionSyntax(left, operatorToken, right);
        }

        return left;
    }

    private ExpressionSyntax ParsePostfixExpression()
    {
        ExpressionSyntax expression = ParsePrimaryExpression();

        while (true)
        {
            if (Current.Kind == SyntaxKind.OpenParenthesisToken)
            {
                expression = ParseCallExpression(expression, null);
                continue;
            }

            if (Current.Kind == SyntaxKind.LessToken && IsTypeArgumentListFollowedByCall())
            {
                TypeArgumentListSyntax typeArguments = ParseTypeArgumentList();
                expression = ParseCallExpression(expression, typeArguments);
                continue;
            }

            if (Current.Kind == SyntaxKind.LessToken && IsTypeArgumentListFollowedByMemberAccess())
            {
                TypeArgumentListSyntax typeArguments = ParseTypeArgumentList();
                SyntaxToken operatorToken = NextToken();
                SyntaxToken memberToken = ParseMemberName();
                expression = new MemberAccessExpressionSyntax(expression, operatorToken, memberToken)
                {
                    ReceiverTypeArguments = typeArguments,
                };
                continue;
            }

            if (Current.Kind == SyntaxKind.OpenBracketToken)
            {
                SyntaxToken openBracket = NextToken();
                (ImmutableArray<ExpressionSyntax> arguments, ImmutableArray<SyntaxToken> commas) =
                    ParseExpressionList(SyntaxKind.CloseBracketToken);
                SyntaxToken closeBracket = MatchToken(SyntaxKind.CloseBracketToken);
                expression = new IndexExpressionSyntax(expression, openBracket, arguments, commas, closeBracket);
                continue;
            }

            if (Current.Kind is SyntaxKind.DotToken or SyntaxKind.ArrowToken)
            {
                SyntaxToken operatorToken = NextToken();
                SyntaxToken memberToken = ParseMemberName();
                expression = new MemberAccessExpressionSyntax(expression, operatorToken, memberToken);
                continue;
            }

            break;
        }

        if (Current.Kind is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken)
        {
            expression = new PostfixUnaryExpressionSyntax(expression, NextToken());
        }

        return expression;
    }

    private CallExpressionSyntax ParseCallExpression(ExpressionSyntax target, TypeArgumentListSyntax? typeArguments)
    {
        SyntaxToken openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
        (ImmutableArray<ExpressionSyntax> arguments, ImmutableArray<SyntaxToken> commas) =
            ParseExpressionList(SyntaxKind.CloseParenthesisToken);
        SyntaxToken closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
        return new CallExpressionSyntax(
            target,
            typeArguments,
            openParenthesis,
            arguments,
            commas,
            closeParenthesis);
    }

    private bool IsTypeArgumentListFollowedByCall()
        => IsTypeArgumentListFollowedBy(SyntaxKind.OpenParenthesisToken);

    private bool IsTypeArgumentListFollowedByMemberAccess()
        => IsTypeArgumentListFollowedBy(SyntaxKind.DotToken);

    private bool IsTypeArgumentListFollowedBy(SyntaxKind followingKind)
    {
        int depth = 0;
        int parentheses = 0;
        for (int offset = 0; ; offset++)
        {
            SyntaxKind kind = Peek(offset).Kind;
            if (kind == SyntaxKind.EndOfFileToken) return false;
            if (kind == SyntaxKind.LessToken)
            {
                depth++;
                continue;
            }
            if (kind == SyntaxKind.GreaterToken)
            {
                depth--;
            }
            else if (kind == SyntaxKind.GreaterGreaterToken)
            {
                depth -= 2;
            }
            else
            {
                // A relational '<' must not scan across statements or expressions
                // looking for an unrelated '>(...)'. Function types may contain
                // balanced parentheses, but an enclosing expression's ')' ends
                // the candidate type argument list.
                if (kind == SyntaxKind.OpenParenthesisToken) parentheses++;
                else if (kind == SyntaxKind.CloseParenthesisToken)
                {
                    if (parentheses == 0) return false;
                    parentheses--;
                }
                else if (!SyntaxFacts.IsTypeName(kind) && kind is not (
                    SyntaxKind.ReadonlyKeyword or SyntaxKind.ConstKeyword or
                    SyntaxKind.FunctionKeyword or SyntaxKind.DotToken or
                    SyntaxKind.StarToken or SyntaxKind.AmpersandToken or
                    SyntaxKind.CommaToken or SyntaxKind.OpenBracketToken or
                    SyntaxKind.CloseBracketToken)) return false;
                continue;
            }

            if (depth == 0) return Peek(offset + 1).Kind == followingKind;
            if (depth < 0) return false;
        }
    }

    private (ImmutableArray<ExpressionSyntax> Arguments, ImmutableArray<SyntaxToken> Commas) ParseExpressionList(
        SyntaxKind closeKind)
    {
        var arguments = ImmutableArray.CreateBuilder<ExpressionSyntax>();
        var commaTokens = ImmutableArray.CreateBuilder<SyntaxToken>();

        while (Current.Kind != closeKind && Current.Kind != SyntaxKind.EndOfFileToken)
        {
            arguments.Add(ParseExpression());
            if (Current.Kind != SyntaxKind.CommaToken)
            {
                break;
            }

            commaTokens.Add(NextToken());
        }

        return (arguments.ToImmutable(), commaTokens.ToImmutable());
    }

    private ExpressionSyntax ParsePrimaryExpression(bool asyncLambda = false)
    {
        if (AtKeywordCursor && asyncLambda) Offer("function");
        if (Current.Kind == SyntaxKind.AsyncKeyword)
        {
            SyntaxToken keyword = NextToken();
            ExpressionSyntax expression = ParsePrimaryExpression(asyncLambda: true);
            if (expression is LambdaExpressionSyntax lambda) return lambda with { AsyncKeyword = keyword };
            Diagnostics.Report(keyword.Location, "async must modify a function or lambda", DiagnosticIds.InvalidAwaitContext);
            return expression;
        }
        if (Current.Kind == SyntaxKind.FunctionKeyword)
        {
            SyntaxToken keyword = NextToken();
            TypeSyntax returnType = ParseType();
            SyntaxToken open = MatchToken(SyntaxKind.OpenParenthesisToken);
            var (parameters, commas) = ParseParameterList();
            SyntaxToken close = MatchToken(SyntaxKind.CloseParenthesisToken);
            return new LambdaExpressionSyntax(null, [], [], null, keyword, returnType, open,
                parameters, commas, close, null, ParseCallableBody(asyncLambda, isInstance: false));
        }

        if (IsArrowLambdaStart()) return ParseArrowLambdaExpression(asyncLambda);

        if (Current.Kind is SyntaxKind.EndOfFileToken or SyntaxKind.SemicolonToken or
            SyntaxKind.CloseParenthesisToken or SyntaxKind.CloseBracketToken or SyntaxKind.CloseBraceToken or
            SyntaxKind.CommaToken || StartsEnclosingDeclaration())
        {
            return new MissingExpressionSyntax(MissingToken(SyntaxKind.IdentifierToken));
        }

        if (Current.Kind == SyntaxKind.CastKeyword)
        {
            SyntaxToken keyword = NextToken();
            SyntaxToken less = MatchToken(SyntaxKind.LessToken);
            TypeSyntax type = ParseType();
            SyntaxToken greater = MatchTypeGreaterToken();
            SyntaxToken open = MatchToken(SyntaxKind.OpenParenthesisToken);
            ExpressionSyntax expression = ParseExpression();
            SyntaxToken close = MatchToken(SyntaxKind.CloseParenthesisToken);
            return new CastExpressionSyntax(keyword, less, type, greater, open, expression, close);
        }

        if (Current.Kind is SyntaxKind.SizeOfKeyword or SyntaxKind.AlignOfKeyword or SyntaxKind.OffsetOfKeyword)
        {
            SyntaxToken keyword = NextToken();
            SyntaxToken open = MatchToken(SyntaxKind.OpenParenthesisToken);
            TypeSyntax type = ParseType();
            SyntaxToken? comma = null;
            SyntaxToken? field = null;
            if (keyword.Kind == SyntaxKind.OffsetOfKeyword)
            {
                comma = MatchToken(SyntaxKind.CommaToken);
                field = MatchToken(SyntaxKind.IdentifierToken);
            }
            SyntaxToken close = MatchToken(SyntaxKind.CloseParenthesisToken);
            return new TypeLayoutExpressionSyntax(keyword, open, type, comma, field, close);
        }

        if (Current.Kind == SyntaxKind.NewKeyword)
        {
            SyntaxToken newKeyword = NextToken();
            ExpressionSyntax? allocator = null;
            SyntaxToken? allocatorOpen = null, allocatorClose = null;
            if (Current.Kind == SyntaxKind.OpenParenthesisToken)
            {
                allocatorOpen = NextToken();
                allocator = ParseExpression();
                allocatorClose = MatchToken(SyntaxKind.CloseParenthesisToken);
            }
            TypeSyntax type = StartsEnclosingDeclaration()
                ? new NamedTypeSyntax([MissingToken(SyntaxKind.IdentifierToken)], [])
                : ParseType(allowArraySuffix: false);

            if (Current.Kind == SyntaxKind.OpenBracketToken)
            {
                SyntaxToken openBracket = NextToken();
                (ImmutableArray<ExpressionSyntax> dimensions, ImmutableArray<SyntaxToken> dimensionCommas) = ParseExpressionList(SyntaxKind.CloseBracketToken);
                SyntaxToken closeBracket = MatchToken(SyntaxKind.CloseBracketToken);
                type = ParseAllocationElementSuffixes(type);
                return new NewExpressionSyntax(
                    newKeyword,
                    type,
                    openBracket,
                    dimensions,
                    dimensionCommas,
                    closeBracket) { Allocator = allocator, AllocatorOpenParenthesis = allocatorOpen, AllocatorCloseParenthesis = allocatorClose };
            }

            SyntaxKind closeKind = Current.Kind switch
            {
                SyntaxKind.OpenBraceToken => SyntaxKind.CloseBraceToken,
                _ => SyntaxKind.CloseParenthesisToken,
            };
            SyntaxToken openDelimiter = closeKind == SyntaxKind.CloseBraceToken
                ? MatchToken(SyntaxKind.OpenBraceToken)
                : MatchToken(SyntaxKind.OpenParenthesisToken);
            (ImmutableArray<ExpressionSyntax> arguments, ImmutableArray<SyntaxToken> commas) =
                ParseExpressionList(closeKind);
            SyntaxToken closeDelimiter = MatchToken(closeKind);
            return new NewExpressionSyntax(
                newKeyword,
                type,
                openDelimiter,
                arguments,
                commas,
                closeDelimiter) { Allocator = allocator, AllocatorOpenParenthesis = allocatorOpen, AllocatorCloseParenthesis = allocatorClose };
        }

        if (Current.Kind == SyntaxKind.FreeKeyword)
        {
            SyntaxToken freeKeyword = NextToken();
            SyntaxToken openParenthesis = MatchToken(SyntaxKind.OpenParenthesisToken);
            ExpressionSyntax pointer = ParseExpression();
            SyntaxToken closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
            return new FreeExpressionSyntax(freeKeyword, openParenthesis, pointer, closeParenthesis);
        }

        if ((Current.Kind != SyntaxKind.VoidKeyword && SyntaxFacts.IsPrimitiveTypeKeyword(Current.Kind) &&
             Peek(1).Kind is SyntaxKind.OpenBracketToken or SyntaxKind.StarToken) ||
            Current.Kind == SyntaxKind.AtomicKeyword)
        {
            TypeSyntax elementType = ParseType(allowArraySuffix: false);
            SyntaxToken openBracket = MatchToken(SyntaxKind.OpenBracketToken);
            (ImmutableArray<ExpressionSyntax> dimensions, ImmutableArray<SyntaxToken> commas) = ParseExpressionList(SyntaxKind.CloseBracketToken);
            SyntaxToken closeBracket = MatchToken(SyntaxKind.CloseBracketToken);
            elementType = ParseAllocationElementSuffixes(elementType);
            return new StackArrayCreationExpressionSyntax(elementType, openBracket, dimensions, commas, closeBracket);
        }

        if (Current.Kind == SyntaxKind.IdentifierToken && IsQualifiedNameFollowedBy(SyntaxKind.OpenBraceToken))
        {
            TypeSyntax type = ParseType(allowArraySuffix: false);
            SyntaxToken openBrace = MatchToken(SyntaxKind.OpenBraceToken);
            (ImmutableArray<ExpressionSyntax> arguments, ImmutableArray<SyntaxToken> commas) =
                ParseExpressionList(SyntaxKind.CloseBraceToken);
            SyntaxToken closeBrace = MatchToken(SyntaxKind.CloseBraceToken);
            return new StructPositionalConstructionExpressionSyntax(
                type,
                openBrace,
                arguments,
                commas,
                closeBrace);
        }

        if (Current.Kind == SyntaxKind.OpenParenthesisToken)
        {
            SyntaxToken openParenthesis = NextToken();
            ExpressionSyntax expression = ParseExpression();
            SyntaxToken closeParenthesis = MatchToken(SyntaxKind.CloseParenthesisToken);
            return new ParenthesizedExpressionSyntax(openParenthesis, expression, closeParenthesis);
        }

        if (Current.Kind is
            SyntaxKind.IntegerLiteralToken or
            SyntaxKind.FloatingPointLiteralToken or
            SyntaxKind.StringLiteralToken or
            SyntaxKind.CharacterLiteralToken or
            SyntaxKind.TrueKeyword or
            SyntaxKind.FalseKeyword or
            SyntaxKind.NullKeyword)
        {
            return new LiteralExpressionSyntax(NextToken());
        }

        if (Current.Kind == SyntaxKind.IdentifierToken)
            return new NameExpressionSyntax(NextToken());

        if (Current.Kind == SyntaxKind.AllocatorKeyword)
        {
            return new NameExpressionSyntax(NextToken() with { Kind = SyntaxKind.IdentifierToken });
        }

        if (Current.Kind == SyntaxKind.ThisKeyword)
        {
            return new ThisExpressionSyntax(NextToken());
        }

        SyntaxToken unexpected = NextToken();
        Diagnostics.ReportUnexpectedToken(
            unexpected.Location,
            unexpected.Kind,
            SyntaxKind.IdentifierToken);
        var missing = new SyntaxToken(
            SyntaxKind.IdentifierToken,
            new TextLocation(unexpected.Location.Source, new TextSpan(unexpected.Location.Span.Start, 0)),
            string.Empty,
            IsMissing: true);
        return new MissingExpressionSyntax(missing);
    }

    private bool IsArrowLambdaStart()
    {
        int offset = 0;
        if (Peek(offset).Kind == SyntaxKind.OpenBracketToken)
        {
            int depth = 0;
            do
            {
                SyntaxKind kind = Peek(offset++).Kind;
                if (kind == SyntaxKind.OpenBracketToken) depth++;
                else if (kind == SyntaxKind.CloseBracketToken) depth--;
                else if (kind == SyntaxKind.EndOfFileToken) return false;
            } while (depth > 0);
        }
        if (Peek(offset).Kind != SyntaxKind.OpenParenthesisToken) return false;
        int parentheses = 0;
        do
        {
            SyntaxKind kind = Peek(offset++).Kind;
            if (kind == SyntaxKind.OpenParenthesisToken) parentheses++;
            else if (kind == SyntaxKind.CloseParenthesisToken) parentheses--;
            else if (kind == SyntaxKind.EndOfFileToken) return false;
        } while (parentheses > 0);
        return Peek(offset).Kind == SyntaxKind.FatArrowToken;
    }

    private LambdaExpressionSyntax ParseArrowLambdaExpression(bool asyncLambda)
    {
        SyntaxToken? openBracket = null;
        SyntaxToken? closeBracket = null;
        var captures = ImmutableArray.CreateBuilder<LambdaCaptureSyntax>();
        var captureCommas = ImmutableArray.CreateBuilder<SyntaxToken>();
        if (Current.Kind == SyntaxKind.OpenBracketToken)
        {
            openBracket = NextToken();
            while (Current.Kind is not (SyntaxKind.CloseBracketToken or SyntaxKind.EndOfFileToken))
            {
                SyntaxToken? readonlyKeyword = Current.Kind == SyntaxKind.ReadonlyKeyword ? NextToken() : null;
                SyntaxToken? moveKeyword = Current.Kind == SyntaxKind.MoveKeyword ? NextToken() : null;
                SyntaxToken? ampersand = Current.Kind == SyntaxKind.AmpersandToken ? NextToken() : null;
                captures.Add(new LambdaCaptureSyntax(readonlyKeyword, ampersand, moveKeyword,
                    MatchToken(SyntaxKind.IdentifierToken)));
                if (Current.Kind != SyntaxKind.CommaToken) break;
                captureCommas.Add(NextToken());
            }
            closeBracket = MatchToken(SyntaxKind.CloseBracketToken);
        }
        SyntaxToken open = MatchToken(SyntaxKind.OpenParenthesisToken);
        var (parameters, commas) = ParseParameterList();
        SyntaxToken close = MatchToken(SyntaxKind.CloseParenthesisToken);
        SyntaxToken arrow = MatchToken(SyntaxKind.FatArrowToken);
        return new LambdaExpressionSyntax(openBracket, captures.ToImmutable(), captureCommas.ToImmutable(),
            closeBracket, null, null, open, parameters, commas, close, arrow, ParseCallableBody(asyncLambda, isInstance: false));
    }

    private TypeSyntax ParseAllocationElementSuffixes(TypeSyntax type) =>
        ParseArrayTypeSuffixes(type, allocation: true);

    private bool IsVariableDeclaration()
    {
        int offset = 0;
        if (Current.Kind is SyntaxKind.ConstKeyword or SyntaxKind.ReadonlyKeyword) offset++;
        if (Peek(offset).Kind == SyntaxKind.VarKeyword) return true;
        return TryScanDeclarationType(ref offset, out _) && FunctionParameterListOffset(offset + 1) < 0;
    }

    // On success offset points to the declarator name. Both local declaration
    // lookahead and block recovery use the same qualified, generic and pointer forms.
    private bool TryScanDeclarationType(ref int offset, out bool continuedAfterDot)
    {
        continuedAfterDot = false;
        SyntaxKind firstKind = Peek(offset).Kind;
        if (!SyntaxFacts.IsTypeName(firstKind))
        {
            return false;
        }

        offset++;
        if (firstKind == SyntaxKind.FunctionKeyword)
        {
            while (Peek(offset).Kind is not (SyntaxKind.OpenParenthesisToken or SyntaxKind.EndOfFileToken or
                   SyntaxKind.SemicolonToken or SyntaxKind.OpenBraceToken or SyntaxKind.CloseBraceToken))
                offset++;
            if (Peek(offset).Kind != SyntaxKind.OpenParenthesisToken) return false;
            int depth = 0;
            do
            {
                SyntaxKind kind = Peek(offset++).Kind;
                if (kind == SyntaxKind.OpenParenthesisToken) depth++;
                else if (kind == SyntaxKind.CloseParenthesisToken) depth--;
                else if (kind is SyntaxKind.EndOfFileToken or SyntaxKind.SemicolonToken or
                         SyntaxKind.OpenBraceToken or SyntaxKind.CloseBraceToken) return false;
            } while (depth > 0);
            if (Peek(offset).Kind == SyntaxKind.StarToken) offset++;
            while (Peek(offset).Kind == SyntaxKind.OpenBracketToken)
            {
                offset++;
                while (Peek(offset).Kind == SyntaxKind.CommaToken) offset++;
                if (Peek(offset).Kind != SyntaxKind.CloseBracketToken) return false;
                offset++;
            }
            return Peek(offset).Kind == SyntaxKind.IdentifierToken;
        }
        if (firstKind == SyntaxKind.IdentifierToken)
        {
            while (Peek(offset).Kind == SyntaxKind.DotToken &&
                   Peek(offset + 1).Kind == SyntaxKind.IdentifierToken)
            {
                SyntaxToken dot = Peek(offset);
                SyntaxToken part = Peek(offset + 1);
                continuedAfterDot |= HasInterveningLineBreak(dot, part);
                offset += 2;
            }
        }

        if (Peek(offset).Kind == SyntaxKind.LessToken)
        {
            int depth = 0;
            do
            {
                SyntaxKind kind = Peek(offset++).Kind;
                if (kind == SyntaxKind.LessToken) depth++;
                else if (kind == SyntaxKind.GreaterToken) depth--;
                else if (kind == SyntaxKind.GreaterGreaterToken) depth -= 2;
                else if (kind is SyntaxKind.EndOfFileToken or SyntaxKind.SemicolonToken or
                         SyntaxKind.OpenBraceToken or SyntaxKind.CloseBraceToken) return false;
                else if (!SyntaxFacts.IsTypeName(kind) && kind is not (SyntaxKind.VarKeyword or SyntaxKind.ReadonlyKeyword or
                         SyntaxKind.ConstKeyword or SyntaxKind.DotToken or SyntaxKind.CommaToken or
                         SyntaxKind.StarToken or SyntaxKind.AmpersandToken or SyntaxKind.OpenBracketToken or
                         SyntaxKind.CloseBracketToken)) return false;
            } while (depth > 0);
            if (depth != 0) return false;
        }

        while (Peek(offset).Kind == SyntaxKind.StarToken)
        {
            offset++;
        }

        if (Peek(offset).Kind == SyntaxKind.ReadonlyKeyword) offset++;

        if (Peek(offset).Kind == SyntaxKind.AmpersandToken)
        {
            offset++;
        }

        while (Peek(offset).Kind == SyntaxKind.OpenBracketToken)
        {
            offset++;
            while (Peek(offset).Kind == SyntaxKind.CommaToken) offset++;
            if (Peek(offset).Kind == SyntaxKind.IntegerLiteralToken)
            {
                offset++;
            }

            if (Peek(offset).Kind != SyntaxKind.CloseBracketToken)
            {
                return false;
            }

            offset++;
        }

        if (Peek(offset).Kind == SyntaxKind.AmpersandToken) offset++;
        return Peek(offset).Kind == SyntaxKind.IdentifierToken;
    }

    private bool IsQualifiedNameFollowedBy(SyntaxKind kind)
    {
        int offset = 0;
        if (Peek(offset).Kind != SyntaxKind.IdentifierToken)
        {
            return false;
        }

        offset++;
        while (Peek(offset).Kind == SyntaxKind.DotToken &&
               Peek(offset + 1).Kind == SyntaxKind.IdentifierToken)
        {
            offset += 2;
        }

        return Peek(offset).Kind == kind;
    }

    private static bool HasInterveningLineBreak(SyntaxToken left, SyntaxToken right) =>
        left.Location.Span.End < right.Location.Span.Start &&
        left.Location.Source.GetLinePosition(left.Location.Span.End).Line !=
        right.Location.Source.GetLinePosition(right.Location.Span.Start).Line;

    private SyntaxToken ParseMemberName() => Current.Kind == SyntaxKind.IdentifierToken &&
        HasInterveningLineBreak(Peek(-1), Current) && StartsEnclosingDeclaration()
        ? MissingToken(SyntaxKind.IdentifierToken) : MatchToken(SyntaxKind.IdentifierToken);

    private SyntaxToken MatchToken(SyntaxKind kind) =>
        Current.Kind == kind ? NextToken() : MissingToken(kind);

    private SyntaxToken MissingToken(SyntaxKind kind)
    {
        if (AtKeywordCursor)
        {
            if (SyntaxFacts.IsKeyword(kind)) Offer(SyntaxFacts.GetKeywordTexts().Single(word => SyntaxFacts.GetKeywordKind(word) == kind));
            throw new CursorReached();
        }
        if (_position > 0 && (Current.Kind == kind ||
            HasInterveningLineBreak(Peek(-1), Current) && StartsEnclosingDeclaration()))
        {
            var previous = Peek(-1).Location;
            var insertion = new TextLocation(previous.Source, new TextSpan(previous.Span.End, 0));
            Diagnostics.Report(insertion, $"expected '{kind}' before the following declaration", DiagnosticIds.UnexpectedToken);
        }
        else Diagnostics.ReportUnexpectedToken(Current.Location, Current.Kind, kind);
        return new SyntaxToken(
            kind,
            new TextLocation(Current.Location.Source, new TextSpan(Current.Location.Span.Start, 0)),
            string.Empty,
            IsMissing: true);
    }

    private SyntaxToken NextToken()
    {
        if (AtKeywordCursor) throw new CursorReached();
        if (_keywordCursor is not null) _completionCancellation.ThrowIfCancellationRequested();
        SyntaxToken current = Current;
        _position++;
        return current;
    }

    private SyntaxToken Peek(int offset)
    {
        int index = _position + offset;
        return index >= _tokens.Count ? _tokens[^1] : _tokens[index];
    }
}
