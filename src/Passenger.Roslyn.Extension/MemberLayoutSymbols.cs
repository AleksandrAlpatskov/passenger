using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Extensions;
using Microsoft.CodeAnalysis.Text;

namespace Passenger.Roslyn.Extension;

public sealed class MemberLayoutSymbols : IExtensionDocumentMessageHandler<MemberLayoutSymbolsAsked, MemberLayoutSymbolsFound>
{
    private const string AttributeUsageName = "System.AttributeUsageAttribute";

    public async Task<MemberLayoutSymbolsFound> ExecuteAsync(MemberLayoutSymbolsAsked message, ExtensionDocumentMessageContext context, CancellationToken cancellationToken)
    {
        Document document = context.Document();
        SourceText text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        string contentHash = TextHash.Of(text.ToString());
        SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || model is null)
        {
            return new MemberLayoutSymbolsFound(contentHash, false, []);
        }

        List<MemberLayoutSymbol> symbols = [];
        foreach (TypeDeclarationSyntax declaration in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(declaration, cancellationToken) is not INamedTypeSymbol type)
            {
                continue;
            }

            symbols.Add(new MemberLayoutSymbol(declaration.SpanStart, AttributesOf(type),
                InterfaceNames(type.AllInterfaces), InterfaceNames(type.Interfaces)));
            foreach (MemberDeclarationSyntax member in declaration.Members)
            {
                ISymbol[] declared = DeclaredSymbols(member, model, cancellationToken);
                if (declared.Length == 0 || declared[0].ContainingType is not { } containingType)
                {
                    continue;
                }

                symbols.Add(new MemberLayoutSymbol(member.SpanStart, AttributesOf(declared),
                    ImplementedInterfaces(containingType, declared, false, cancellationToken),
                    ImplementedInterfaces(containingType, declared, true, cancellationToken)));
            }
        }

        return new MemberLayoutSymbolsFound(contentHash, true, symbols);
    }

    private static ISymbol[] DeclaredSymbols(MemberDeclarationSyntax member, SemanticModel model, CancellationToken cancellationToken)
    {
        IEnumerable<VariableDeclaratorSyntax>? variables = member switch
        {
            FieldDeclarationSyntax field => field.Declaration.Variables,
            EventFieldDeclarationSyntax eventField => eventField.Declaration.Variables,
            _ => null,
        };
        if (variables is not null)
        {
            return variables.Select(variable => model.GetDeclaredSymbol(variable, cancellationToken))
                .OfType<ISymbol>().ToArray();
        }

        return model.GetDeclaredSymbol(member, cancellationToken) is { } symbol ? [symbol] : [];
    }

    private static IReadOnlyList<string> AttributesOf(ISymbol symbol)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        AddAttributes(symbol, names, declared: true);
        foreach (ISymbol ancestor in Ancestors(symbol))
        {
            AddAttributes(ancestor, names, declared: false);
        }
        return names.Order(StringComparer.Ordinal).ToArray();
    }

    private static IReadOnlyList<string> AttributesOf(IReadOnlyList<ISymbol> symbols)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (ISymbol symbol in symbols)
        {
            names.UnionWith(AttributesOf(symbol));
        }
        return names.Order(StringComparer.Ordinal).ToArray();
    }

    private static void AddAttributes(ISymbol symbol, ISet<string> names, bool declared)
    {
        foreach (AttributeData attribute in symbol.GetAttributes())
        {
            if (attribute.AttributeClass is { } type && (declared || Inherits(type)))
            {
                names.Add(TypeName(type));
            }
        }
    }

    private static IEnumerable<ISymbol> Ancestors(ISymbol symbol)
    {
        switch (symbol)
        {
            case INamedTypeSymbol type:
                for (INamedTypeSymbol? baseType = type.BaseType; baseType is not null; baseType = baseType.BaseType)
                {
                    yield return baseType;
                }
                break;
            case IMethodSymbol method:
                for (IMethodSymbol? overridden = method.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
                {
                    yield return overridden;
                }
                break;
            case IPropertySymbol property:
                for (IPropertySymbol? overridden = property.OverriddenProperty; overridden is not null; overridden = overridden.OverriddenProperty)
                {
                    yield return overridden;
                }
                break;
            case IEventSymbol @event:
                for (IEventSymbol? overridden = @event.OverriddenEvent; overridden is not null; overridden = overridden.OverriddenEvent)
                {
                    yield return overridden;
                }
                break;
        }
    }

    private static bool Inherits(INamedTypeSymbol attributeType)
    {
        for (INamedTypeSymbol? current = attributeType; current is not null; current = current.BaseType)
        {
            AttributeData? usage = current.GetAttributes().FirstOrDefault(attribute =>
                attribute.AttributeClass?.ToDisplayString() == AttributeUsageName);
            if (usage is null)
            {
                continue;
            }
            KeyValuePair<string, TypedConstant> inherited = usage.NamedArguments.FirstOrDefault(argument => argument.Key == "Inherited");
            return inherited.Value.Value is not bool value || value;
        }
        return true;
    }

    private static IReadOnlyList<string> InterfaceNames(IEnumerable<INamedTypeSymbol> interfaces) =>
        interfaces.Select(TypeName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private static IReadOnlyList<string> ImplementedInterfaces(INamedTypeSymbol type, IReadOnlyList<ISymbol> members, bool immediate,
        CancellationToken cancellationToken)
    {
        IEnumerable<INamedTypeSymbol> interfaces = immediate ? type.Interfaces : type.AllInterfaces;
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (INamedTypeSymbol implemented in interfaces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (ISymbol contract in implemented.GetMembers())
            {
                ISymbol? implementation = Normalize(type.FindImplementationForInterfaceMember(contract));
                if (implementation is not null && members.Any(member =>
                    SymbolEqualityComparer.Default.Equals(Normalize(member), implementation)))
                {
                    names.Add(TypeName(implemented));
                    break;
                }
            }
        }
        return names.Order(StringComparer.Ordinal).ToArray();
    }

    private static ISymbol? Normalize(ISymbol? symbol) =>
        symbol is IMethodSymbol { AssociatedSymbol: { } associated } ? associated : symbol;

    private static string TypeName(INamedTypeSymbol type)
    {
        string name = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        return name.StartsWith("global::", StringComparison.Ordinal) ? name[8..] : name;
    }
}
