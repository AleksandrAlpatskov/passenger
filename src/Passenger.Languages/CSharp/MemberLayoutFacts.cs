using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Passenger.Languages;

namespace Passenger.Languages.CSharp;

internal static class CSharpMemberLayoutFacts
{
    public static MemberLayoutTypeFacts Of(TypeDeclarationSyntax type, MemberLayoutSemantics? semantics)
    {
        MemberLayoutDeclarationFacts declaration = Of(type, null, semantics);
        MemberLayoutDeclarationFacts[] members = [.. type.Members.Select(member => Of(type, member, semantics))];
        return new MemberLayoutTypeFacts(declaration, members);
    }

    private static MemberLayoutDeclarationFacts Of(
        TypeDeclarationSyntax type,
        MemberDeclarationSyntax? member,
        MemberLayoutSemantics? semantics)
    {
        SyntaxNode node = member ?? type;
        MemberLayoutSemanticInfo? semanticInfo = semantics?.TryGet(node.SpanStart, out MemberLayoutSemanticInfo? found) == true
            ? found : null;
        SyntaxTokenList modifiers = member?.Modifiers ?? type.Modifiers;
        string kind = member is null ? TypeKindOf(type) : MemberKindOf(member);
        string name = member is null ? type.Identifier.ValueText : NameOf(member);
        IReadOnlyList<string> syntacticInterfaces = member is null
            ? type.BaseList?.Types.Select(baseType => baseType.Type.ToString()).ToArray() ?? []
            : ExplicitInterfaceOf(member) is { } explicitInterface ? [explicitInterface] : [];
        return new MemberLayoutDeclarationFacts(
            kind,
            name,
            AccessibilityOf(type, member, modifiers),
            new HashSet<string>(modifiers.Select(token => token.ValueText.ToLowerInvariant()), StringComparer.Ordinal),
            AttributesOf(node),
            semanticInfo?.Attributes ?? [],
            semanticInfo?.Interfaces ?? [],
            semanticInfo?.ImmediateInterfaces ?? [],
            syntacticInterfaces,
            syntacticInterfaces,
            semanticInfo is not null);
    }

    private static string TypeKindOf(TypeDeclarationSyntax type) => type switch
    {
        ClassDeclarationSyntax => "Class",
        StructDeclarationSyntax => "Struct",
        InterfaceDeclarationSyntax => "Interface",
        RecordDeclarationSyntax => "Record",
        _ => "",
    };

    private static string MemberKindOf(MemberDeclarationSyntax member) => member switch
    {
        FieldDeclarationSyntax field when field.Modifiers.Any(SyntaxKind.ConstKeyword) => "Constant",
        FieldDeclarationSyntax => "Field",
        ConstructorDeclarationSyntax or DestructorDeclarationSyntax => "Constructor",
        PropertyDeclarationSyntax => "Property",
        IndexerDeclarationSyntax => "Indexer",
        MethodDeclarationSyntax or OperatorDeclarationSyntax or ConversionOperatorDeclarationSyntax => "Method",
        EventDeclarationSyntax or EventFieldDeclarationSyntax => "Event",
        EnumDeclarationSyntax => "Enum",
        DelegateDeclarationSyntax => "Delegate",
        BaseTypeDeclarationSyntax => "Type",
        _ => "",
    };

    private static string NameOf(MemberDeclarationSyntax member) => member switch
    {
        BaseFieldDeclarationSyntax field => field.Declaration.Variables.FirstOrDefault()?.Identifier.ValueText ?? "",
        BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
        BaseMethodDeclarationSyntax method => method switch
        {
            MethodDeclarationSyntax named => named.Identifier.ValueText,
            ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText,
            DestructorDeclarationSyntax destructor => destructor.Identifier.ValueText,
            OperatorDeclarationSyntax op => op.OperatorToken.ValueText,
            ConversionOperatorDeclarationSyntax conversion => conversion.Type.ToString(),
            _ => "",
        },
        PropertyDeclarationSyntax property => property.Identifier.ValueText,
        IndexerDeclarationSyntax => "this",
        EventDeclarationSyntax evt => evt.Identifier.ValueText,
        DelegateDeclarationSyntax declaration => declaration.Identifier.ValueText,
        _ => "",
    };

    private static string? ExplicitInterfaceOf(MemberDeclarationSyntax member) => member switch
    {
        MethodDeclarationSyntax { ExplicitInterfaceSpecifier: { } explicitMethod } => explicitMethod.Name.ToString(),
        PropertyDeclarationSyntax { ExplicitInterfaceSpecifier: { } explicitProperty } => explicitProperty.Name.ToString(),
        _ => null,
    };

    private static string AccessibilityOf(TypeDeclarationSyntax type, MemberDeclarationSyntax? member, SyntaxTokenList modifiers)
    {
        bool isPrivate = modifiers.Any(SyntaxKind.PrivateKeyword);
        bool isProtected = modifiers.Any(SyntaxKind.ProtectedKeyword);
        bool isInternal = modifiers.Any(SyntaxKind.InternalKeyword);
        return modifiers.Any(SyntaxKind.PublicKeyword) ? "public"
            : isProtected && isInternal ? "protected-internal"
            : isProtected && isPrivate ? "private-protected"
            : isProtected ? "protected"
            : isInternal ? "internal"
            : member is null && type.Parent is CompilationUnitSyntax or NamespaceDeclarationSyntax or FileScopedNamespaceDeclarationSyntax
                ? "internal" : "private";
    }

    private static IReadOnlyList<string> AttributesOf(SyntaxNode node) =>
        node switch
        {
            TypeDeclarationSyntax type => type.AttributeLists.SelectMany(list => list.Attributes)
                .Select(attribute => attribute.Name.ToString()).ToArray(),
            MemberDeclarationSyntax member => member.AttributeLists.SelectMany(list => list.Attributes)
                .Select(attribute => attribute.Name.ToString()).ToArray(),
            _ => [],
        };
}
