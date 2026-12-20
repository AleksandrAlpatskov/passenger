using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Passenger.Languages;
using Passenger.Languages.CSharp;

namespace Passenger.UnitTests.Languages;

public sealed class ReorderMembersTests
{
    private const string Rules = "constant | | keep; field static readonly | | keep; field static | | keep; field | | keep; "
        + "constructor | | keep; property | | keep; method | private,protected,public | name";

    [Fact]
    public void First_matching_rule_and_each_groups_order_are_stable() => Cases.All(
        ("the first rule puts static readonly fields before other static fields, and methods follow accessibility and name", () =>
        {
            const string code = """
                class C
                {
                    public void Z() { }
                    private void Save() { }
                    protected void P() { }
                    static int other;
                    static readonly int first;
                    const int Constant = 1;
                    private void Load() { }
                }
                """;
            string ordered = Order(code, Rules);
            Assert.True(Before(ordered, "Constant", "first") && Before(ordered, "first", "other")
                && Before(ordered, "other", "Load") && Before(ordered, "Load", "Save")
                && Before(ordered, "Save", "P") && Before(ordered, "P", "Z"), ordered);
            Assert.Equal(ordered, Order(ordered, Rules));
        }),
        ("changing the accessibility order changes the result", () =>
        {
            const string code = "class C { private void A() {} public void B() {} }";
            string ordered = Order(code, "method | public,private | name");
            Assert.True(Before(ordered, " B(", " A("), ordered);
        }),
        ("keep leaves names in their original order and unmatched declarations remain together in their order", () =>
        {
            const string code = """
                class C
                {
                    event System.Action Changed;
                    private void Z() { }
                    public int Value { get; set; }
                    private void A() { }
                    class Nested { }
                }
                """;
            string ordered = Order(code, "method | private | keep");
            Assert.True(Before(ordered, "Z()", "A()") && Before(ordered, "A()", "Changed")
                && Before(ordered, "Changed", "Value") && Before(ordered, "Value", "Nested"), ordered);
            Assert.Equal(ordered, Order(ordered, "method | private | keep"));
        }),
        ("an accessibility filter matches any listed accessibility", () =>
        {
            const string code = "class C { public void Z() {} protected void B() {} private void A() {} }";
            string ordered = Order(code, "method private protected | protected,private | name");
            Assert.True(Before(ordered, " B(", " A(") && Before(ordered, " A(", " Z("), ordered);
        }));

    [Fact]
    public void Default_xml_layout_orders_members_and_is_idempotent()
    {
        const string code = """
            class C
            {
                public void Z() { }
                private void Save() { }
                protected void P() { }
                static int other;
                static readonly int first;
                const int Constant = 1;
                private void Load() { }
            }
            """;
        string ordered = Order(code, MemberLayout.DefaultXml);
        Assert.True(Before(ordered, "Constant", "first") && Before(ordered, "first", "other")
                && Before(ordered, "first", "Load") && Before(ordered, "Load", "Save")
                && Before(ordered, "Save", "P") && Before(ordered, "P", "Z"), ordered);
        Assert.Equal(ordered, Order(ordered, MemberLayout.DefaultXml));
    }

    [Fact]
    public void Default_with_regions_groups_members_and_is_idempotent()
    {
        const string code = """
            class C
            {
                public void Z() { }
                private void Save() { }
                protected void P() { }
                private void Load() { }
                class Z { }
                class A { }
            }
            """;
        Assert.True(MemberLayout.TryRead(MemberLayout.DefaultWithRegionsXml, out MemberLayout? layout, out string? why), why);
        string ordered = Apply(code, layout!);
        Assert.True(Before(ordered, "void Load()", "void Save()") && Before(ordered, "void Save()", "void P()")
            && Before(ordered, "void P()", "void Z()") && Before(ordered, "class A", "class Z"), ordered);
        Assert.Contains("#region Nested type: A", ordered, StringComparison.Ordinal);
        Assert.Contains("#region Nested type: Z", ordered, StringComparison.Ordinal);
        Assert.Equal(ordered, Apply(ordered, layout!));
    }

    [Fact]
    public void Xml_summaries_move_with_their_methods_and_properties()
    {
        const string code = """
            class C
            {
                /// <summary>Zulu property.</summary>
                public int Z { get; }
                /// <summary>Zulu method.</summary>
                private void Z() { }
                /// <summary>Alpha property.</summary>
                public int A { get; }
                /// <summary>Alpha method.</summary>
                private void A() { }
            }
            """;
        string ordered = Order(code, "method | | name; property | | name");
        Assert.True(Before(ordered, "void A()", "void Z()") && Before(ordered, "int A {", "int Z {"), ordered);
        Assert.Contains("/// <summary>Alpha method.</summary>\n    private void A()", ordered, StringComparison.Ordinal);
        Assert.Contains("/// <summary>Zulu method.</summary>\n    private void Z()", ordered, StringComparison.Ordinal);
        Assert.Contains("/// <summary>Alpha property.</summary>\n    public int A { get; }", ordered, StringComparison.Ordinal);
        Assert.Contains("/// <summary>Zulu property.</summary>\n    public int Z { get; }", ordered, StringComparison.Ordinal);
    }

    [Fact]
    public void Xml_regions_support_grouping_and_remove_existing_regions()
    {
        const string layout = """
            <Patterns xmlns="urn:passenger:member-reordering-patterns">
              <TypePattern DisplayName="Default" RemoveRegions="All">
                <Region Name="Nested type: ${0}">
                  <Region.GroupBy><Name /></Region.GroupBy>
                  <Entry DisplayName="Nested Types">
                    <Entry.Match><Kind Is="Type" /></Entry.Match>
                    <Entry.SortBy><Name /></Entry.SortBy>
                  </Entry>
                </Region>
              </TypePattern>
            </Patterns>
            """;
        const string code = """
            class C
            {
            #region Old
                class Z { }
                class A { }
            #endregion
            }
            """;
        string ordered = Order(code, layout);
        Assert.True(Before(ordered, "class A", "class Z"), ordered);
        Assert.Contains("#region Nested type: A", ordered, StringComparison.Ordinal);
        Assert.DoesNotContain("#region Old", ordered, StringComparison.Ordinal);
        Assert.Equal(ordered, Order(ordered, layout));
    }

    [Fact]
    public void Xml_layout_sorts_accessibility_in_the_configured_order()
    {
        const string layout = """
            <Patterns xmlns="urn:passenger:member-reordering-patterns">
              <TypePattern DisplayName="Default">
                <Entry DisplayName="Methods">
                  <Entry.Match><Kind Is="Method" /></Entry.Match>
                  <Entry.SortBy>
                    <Access Order="Private,Protected,Public" />
                    <Name />
                  </Entry.SortBy>
                </Entry>
              </TypePattern>
            </Patterns>
            """;
        const string code = "class C { public void Z() {} protected void B() {} private void A() {} }";
        string ordered = Order(code, layout);
        Assert.True(Before(ordered, "void A()", "void B()") && Before(ordered, "void B()", "void Z()"), ordered);
    }

    [Fact]
    public void JetBrains_layouts_can_be_pasted_with_their_access_order_syntax()
    {
        const string layout = """
            <Patterns xmlns="urn:schemas-jetbrains-com:member-reordering-patterns">
              <TypePattern DisplayName="Default Pattern">
                <Entry DisplayName="Methods">
                  <Entry.Match><Kind Is="Method" /></Entry.Match>
                  <Entry.SortBy>
                    <Access Order="public private protected " />
                    <Name />
                  </Entry.SortBy>
                </Entry>
              </TypePattern>
            </Patterns>
            """;
        const string code = """
            class C
            {
                private void Zulu() { }
                public void Zed() { }
                private void Alpha() { }
                protected void Middle() { }
            }
            """;
        string ordered = Order(code, layout);
        Assert.True(Before(ordered, "void Zed()", "void Alpha()")
            && Before(ordered, "void Alpha()", "void Zulu()")
            && Before(ordered, "void Zulu()", "void Middle()"), ordered);
        Assert.Equal(ordered, Order(code, layout.Replace(
            "urn:schemas-jetbrains-com:member-reordering-patterns",
            "urn:passenger:member-reordering-patterns",
            StringComparison.Ordinal)));
        Assert.Equal(ordered, Order(code, layout.Replace(
            " xmlns=\"urn:schemas-jetbrains-com:member-reordering-patterns\"", string.Empty, StringComparison.Ordinal)));
        const string defaultAccess = """
            <Patterns xmlns="urn:schemas-jetbrains-com:member-reordering-patterns">
              <TypePattern DisplayName="Default Pattern">
                <Entry DisplayName="Methods">
                  <Entry.Match><Kind Is="Method" /></Entry.Match>
                  <Entry.SortBy><Access /><Name /></Entry.SortBy>
                </Entry>
              </TypePattern>
            </Patterns>
            """;
        string defaultOrdered = Order(code, defaultAccess);
        Assert.True(Before(defaultOrdered, "void Alpha()", "void Zulu()")
            && Before(defaultOrdered, "void Zulu()", "void Middle()")
            && Before(defaultOrdered, "void Middle()", "void Zed()"), defaultOrdered);
    }

    [Fact]
    public void Rule_evaluation_uses_language_neutral_declaration_facts()
    {
        const string layoutText = """
            <Patterns xmlns="urn:passenger:member-reordering-patterns">
              <TypePattern DisplayName="Classes">
                <TypePattern.Match><Kind Is="Class" /></TypePattern.Match>
                <Entry DisplayName="Static methods">
                  <Entry.Match>
                    <And><Kind Is="Method" /><Static /></And>
                  </Entry.Match>
                  <Entry.SortBy>
                    <Access Order="Private,Public" />
                    <Name />
                  </Entry.SortBy>
                </Entry>
              </TypePattern>
            </Patterns>
            """;
        Assert.True(MemberLayout.TryRead(layoutText, out MemberLayout? layout, out string? why), why);

        static MemberLayoutDeclarationFacts Declaration(
            string kind,
            string name,
            string accessibility,
            params string[] modifiers) =>
            new(kind, name, accessibility, new HashSet<string>(modifiers, StringComparer.Ordinal),
                [], [], [], [], [], [], false);

        MemberLayoutTypeFacts type = new(
            Declaration("Class", "Fixture", "internal"),
            [
                Declaration("Method", "Zulu", "public", "static"),
                Declaration("Method", "Alpha", "private", "static"),
                Declaration("Field", "Other", "private", "static"),
            ]);

        MemberLayout.Key[] keys = [.. type.Members.Select((member, index) => layout!.KeyOf(type, member, index))];
        Assert.True(keys[1].CompareTo(keys[0]) < 0);
        Assert.Equal(1, keys[2].Group);
    }

    [Fact]
    public void Xml_fallback_and_matched_entries_without_sort_keys_keep_relative_order()
    {
        const string layout = """
            <Patterns xmlns="urn:passenger:member-reordering-patterns">
              <TypePattern DisplayName="Default Pattern">
                <Entry DisplayName="Properties">
                  <Entry.Match><Kind Is="Property" /></Entry.Match>
                </Entry>
                <Entry DisplayName="All other members" />
              </TypePattern>
            </Patterns>
            """;
        const string code = """
            class C
            {
                public int Z { get; }
                public void PublicZ() { }
                private void PrivateZ() { }
                public int A { get; }
                public void PublicA() { }
                private void PrivateA() { }
            }
            """;
        string ordered = Order(code, layout);
        Assert.True(Before(ordered, "int Z {", "int A {")
            && Before(ordered, "void PublicZ()", "void PrivateZ()")
            && Before(ordered, "void PrivateZ()", "void PublicA()")
            && Before(ordered, "void PublicA()", "void PrivateA()"), ordered);
        Assert.Equal(ordered, Order(ordered, layout));
    }

    [Fact]
    public void Xml_fallback_and_specific_entries_use_their_own_sort_keys()
    {
        const string fallbackLayout = """
            <Patterns xmlns="urn:passenger:member-reordering-patterns">
              <TypePattern DisplayName="Default Pattern">
                <Entry DisplayName="All other members">
                  <Entry.SortBy>
                    <Access Order="Private,Protected,Public" />
                    <Name />
                  </Entry.SortBy>
                </Entry>
              </TypePattern>
            </Patterns>
            """;
        const string code = """
            class C
            {
                public int Z { get; }
                public int A { get; }
                public void Zed() { }
                private void Zulu() { }
                private void Alpha() { }
            }
            """;
        string fallbackOrdered = Order(code, fallbackLayout);
        Assert.True(Before(fallbackOrdered, "void Alpha()", "void Zulu()")
            && Before(fallbackOrdered, "void Zulu()", "int A {")
            && Before(fallbackOrdered, "int A {", "int Z {")
            && Before(fallbackOrdered, "int Z {", "void Zed()"), fallbackOrdered);

        const string specificLayout = """
            <Patterns xmlns="urn:passenger:member-reordering-patterns">
              <TypePattern DisplayName="Default Pattern">
                <Entry DisplayName="Methods" Priority="10">
                  <Entry.Match><Kind Is="Method" /></Entry.Match>
                  <Entry.SortBy><Access Order="Public,Private" /><Name /></Entry.SortBy>
                </Entry>
                <Entry DisplayName="All other members">
                  <Entry.SortBy><Access Order="Private,Public" /><Name /></Entry.SortBy>
                </Entry>
              </TypePattern>
            </Patterns>
            """;
        string specificOrdered = Order(code, specificLayout);
        Assert.True(Before(specificOrdered, "void Zed()", "void Alpha()")
            && Before(specificOrdered, "void Alpha()", "void Zulu()")
            && Before(specificOrdered, "void Zulu()", "int A {")
            && Before(specificOrdered, "int A {", "int Z {"), specificOrdered);
        Assert.Equal(specificOrdered, Order(specificOrdered, specificLayout));
    }

    [Fact]
    public void Member_layout_requires_the_generic_patterns_root()
    {
        Assert.False(MemberLayout.TryRead("<PassengerPatterns />", out _, out string? why));
        Assert.Equal("The XML root must be Patterns", why);
    }

    [Fact]
    public void Xml_type_patterns_can_match_attributes_and_keep_their_types_stable()
    {
        const string layout = """
            <Patterns xmlns="urn:passenger:member-reordering-patterns">
              <TypePattern DisplayName="Keep" Priority="10">
                <TypePattern.Match><HasAttribute Name="KeepOrder" /></TypePattern.Match>
              </TypePattern>
              <TypePattern DisplayName="Default">
                <Entry DisplayName="Methods">
                  <Entry.Match><Kind Is="Method" /></Entry.Match>
                  <Entry.SortBy><Name /></Entry.SortBy>
                </Entry>
              </TypePattern>
            </Patterns>
            """;
        const string code = """
            class C
            {
                void Z() { }
                void A() { }
            }
            [KeepOrder]
            class D
            {
                void Z() { }
                void A() { }
            }
            """;
        string ordered = Order(code, layout);
        int c = ordered.IndexOf("class C", StringComparison.Ordinal);
        int d = ordered.IndexOf("class D", StringComparison.Ordinal);
        Assert.True(ordered.IndexOf("void A()", c, StringComparison.Ordinal) < ordered.IndexOf("void Z()", c, StringComparison.Ordinal), ordered);
        Assert.True(ordered.IndexOf("void Z()", d, StringComparison.Ordinal) < ordered.IndexOf("void A()", d, StringComparison.Ordinal), ordered);
    }

    [Fact]
    public void Xml_layout_accepts_supported_pattern_and_sort_elements()
    {
        const string layout = """
            <Patterns xmlns="urn:passenger:member-reordering-patterns">
              <TypePattern DisplayName="Tests" Priority="10" RemoveRegions="All">
                <TypePattern.Match>
                  <And>
                    <Kind Is="Class" />
                    <HasMember>
                      <And>
                        <Kind Is="Method" />
                        <HasAttribute Name="FactAttribute" Inherited="True" />
                      </And>
                    </HasMember>
                  </And>
                </TypePattern.Match>
                <Entry DisplayName="Implementations" Priority="5">
                  <Entry.Match>
                    <And>
                      <Kind Is="Member" />
                      <ImplementsInterface Name="System.IDisposable" />
                    </And>
                  </Entry.Match>
                  <Entry.SortBy>
                    <ImplementsInterface Immediate="true" />
                    <Kind>
                      <Kind.Order>
                        <DeclarationKind>Method</DeclarationKind>
                        <DeclarationKind>Property</DeclarationKind>
                      </Kind.Order>
                    </Kind>
                  </Entry.SortBy>
                </Entry>
              </TypePattern>
            </Patterns>
            """;
        Assert.True(MemberLayout.TryRead(layout, out _, out string? why), why);
    }

    [Fact]
    public void Interface_name_does_not_match_every_member_of_a_type_with_a_base_class()
    {
        const string layout = """
            <Patterns xmlns="urn:passenger:member-reordering-patterns">
              <TypePattern DisplayName="Default">
                <Entry DisplayName="Interface members">
                  <Entry.Match>
                    <ImplementsInterface Name="Base" />
                  </Entry.Match>
                  <Entry.SortBy><Name /></Entry.SortBy>
                </Entry>
              </TypePattern>
            </Patterns>
            """;
        const string code = "class Base { } class C : Base { void Z() { } void A() { } }";
        Assert.Equal(code, Order(code, layout));
    }

    [Fact]
    public void Initializers_keep_their_execution_order_even_when_the_rules_ask_otherwise()
    {
        const string code = """
            class C
            {
                static int later = Next(1);
                static readonly int earlier = Next(2);
                int instance = Next(3);
                int Property { get; } = Next(4);
                static int Next(int n) => n;
            }
            """;
        string ordered = Order(code, Rules);
        Assert.True(Before(ordered, "Next(1)", "Next(2)") && Before(ordered, "Next(3)", "Next(4)"), ordered);
        Assert.Equal(ordered, Order(ordered, Rules));
    }

    [Fact]
    public void Directives_and_layout_attributes_are_left_alone_but_partial_declarations_are_ordered()
    {
        const string code = """
            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
            class A { void Z() {} void A() {} }
            partial class B { void Z() {} void A() {} }
            partial class B { void D() {} void C() {} }
            class C
            {
                void Z() {}
            #if DEBUG
                void A() {}
            #endif
            }
            """;
        string ordered = Order(code, "method | | name");
        int attributed = ordered.IndexOf("class A", StringComparison.Ordinal);
        int partialOne = ordered.IndexOf("partial class B", StringComparison.Ordinal);
        int partialTwo = ordered.IndexOf("partial class B", partialOne + 1, StringComparison.Ordinal);
        int directiveType = ordered.IndexOf("class C", StringComparison.Ordinal);
        Assert.True(ordered.IndexOf("void Z()", attributed, StringComparison.Ordinal)
            < ordered.IndexOf("void A()", attributed, StringComparison.Ordinal), ordered);
        Assert.True(ordered.IndexOf("void A()", partialOne, StringComparison.Ordinal)
            < ordered.IndexOf("void Z()", partialOne, StringComparison.Ordinal)
            && ordered.IndexOf("void C()", partialTwo, StringComparison.Ordinal)
            < ordered.IndexOf("void D()", partialTwo, StringComparison.Ordinal), ordered);
        Assert.True(ordered.IndexOf("void Z()", directiveType, StringComparison.Ordinal)
            < ordered.IndexOf("void A()", directiveType, StringComparison.Ordinal), ordered);
        Assert.Equal(ordered, Order(ordered, "method | | name"));
    }

    [Fact]
    public void Struct_storage_and_nested_changes_keep_their_order_and_comments()
    {
        const string code = """
            struct S
            {
                public int First;
                public int Property { get; set; }
                public int Second;
                // This comment belongs to Z.
                private void Z() {}
                private void A() {}
            }
            class Outer
            {
                class Nested
                {
                    void Z() {}
                    void A() {}
                }
                void Z() {}
                void A() {}
            }
            """;
        string ordered = Order(code, "method | | name; field | | name; property | | name; type | | name");
        Assert.True(Before(ordered, "First", "Property") && Before(ordered, "Property", "Second"), ordered);
        Assert.Contains("// This comment belongs to Z.\n    private void Z()", ordered, StringComparison.Ordinal);
        int nested = ordered.IndexOf("class Nested", StringComparison.Ordinal);
        Assert.True(ordered.IndexOf("void A()", nested, StringComparison.Ordinal) < ordered.IndexOf("void Z()", nested, StringComparison.Ordinal), ordered);
        Assert.Equal(ordered, Order(ordered, "method | | name; field | | name; property | | name; type | | name"));
    }

    [Fact]
    public void Struct_property_with_a_field_backed_accessor_keeps_its_storage_place()
    {
        const string code = "struct S { public int First; public int Value { get; set => field = value; } }";
        string ordered = Order(code, "property | | keep; field | | keep");
        Assert.True(Before(ordered, "First", "Value"), ordered);
        Assert.Equal(ordered, Order(ordered, "property | | keep; field | | keep"));
    }

    [Fact]
    public void Structs_with_primary_constructors_keep_compiler_generated_storage_in_place()
    {
        const string code = "struct S(int x) { int Z() => x; int A() => x; }";
        Assert.Equal(code, Order(code, "method | | name"));
    }

    [Fact]
    public void Malformed_rules_are_refused()
    {
        Assert.False(MemberLayout.TryRead("field statik | private | name", out _, out string? why));
        Assert.NotNull(why);
    }

    private static bool Before(string text, string first, string second) =>
        text.IndexOf(first, StringComparison.Ordinal) < text.IndexOf(second, StringComparison.Ordinal);

    private static string Order(string text, string rules)
    {
        Assert.True(MemberLayout.TryRead(rules, out MemberLayout? layout, out string? why), why);
        return Apply(text, layout!);
    }

    private static string Apply(string text, MemberLayout layout)
    {
        SyntaxTree tree = CSharpParsing.Parse(text);
        return tree.GetText().WithChanges(ReorderMembers.Plan(tree, layout).Changes).ToString();
    }
}
