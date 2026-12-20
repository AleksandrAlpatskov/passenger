namespace Passenger.Languages;

internal sealed record MemberLayoutDeclarationFacts(
    string Kind,
    string Name,
    string Accessibility,
    IReadOnlySet<string> Modifiers,
    IReadOnlyList<string> Attributes,
    IReadOnlyList<string> SemanticAttributes,
    IReadOnlyList<string> Interfaces,
    IReadOnlyList<string> ImmediateInterfaces,
    IReadOnlyList<string> SyntacticInterfaces,
    IReadOnlyList<string> SyntacticImmediateInterfaces,
    bool HasSemanticFacts)
{
    public IReadOnlyList<string> InterfacesFor(bool immediate) =>
        HasSemanticFacts
            ? immediate ? ImmediateInterfaces : Interfaces
            : immediate ? SyntacticImmediateInterfaces : SyntacticInterfaces;
}

internal sealed record MemberLayoutTypeFacts(
    MemberLayoutDeclarationFacts Declaration,
    IReadOnlyList<MemberLayoutDeclarationFacts> Members);
