using System.Xml;
using System.Xml.Linq;
using Passenger.Languages;
using Passenger.Core;

namespace Passenger.Languages.CSharp;

public sealed record MemberLayoutSemanticInfo(
    IReadOnlyList<string> Attributes,
    IReadOnlyList<string> Interfaces,
    IReadOnlyList<string> ImmediateInterfaces);

public sealed class MemberLayoutSemantics
{
    private readonly IReadOnlyDictionary<int, MemberLayoutSemanticInfo> declarations;

    public MemberLayoutSemantics(IReadOnlyDictionary<int, MemberLayoutSemanticInfo> declarations) =>
        this.declarations = declarations;

    public bool TryGet(int spanStart, out MemberLayoutSemanticInfo? info) =>
        declarations.TryGetValue(spanStart, out info);
}

/// <summary>Ordered rules for C# member layout. A rule is a kind and optional modifiers or accessibilities, then an
/// accessibility order and either "name" or "keep", separated by vertical bars.</summary>
public sealed class MemberLayout
{
    internal const string NamespaceUri = "urn:passenger:member-reordering-patterns";
    private static readonly string[] Kinds = ["any", "constant", "field", "constructor", "property", "method", "event", "type"];
    private static readonly string[] Modifiers = ["static", "readonly", "abstract", "virtual", "override", "sealed", "async", "extern", "unsafe", "volatile", "partial", "required"];
    private static readonly string[] Accessibilities = ["private", "private-protected", "protected", "internal", "protected-internal", "public"];

    public static readonly string DefaultXml = ReadDefaultXml();

    public static readonly string DefaultWithRegionsXml = WithRegions(DefaultXml);

    [VerbatimWords("a built-in member-layout XML resource missing, which only a broken build reaches and a bug report reads")]
    private static string ReadDefaultXml()
    {
        using Stream stream = typeof(MemberLayout).Assembly.GetManifestResourceStream("CSharp/MemberLayout.Default.xml")
            ?? throw new InvalidOperationException("The default C# member layout resource is missing");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    private static string WithRegions(string xml)
    {
        XNamespace nameSpace = NamespaceUri;
        XDocument document = ReadXml(xml);
        foreach (XElement entry in document.Descendants(nameSpace + "Entry"))
        {
            string? typePattern = (string?)entry.Ancestors(nameSpace + "TypePattern").FirstOrDefault()?.Attribute("DisplayName");
            string? displayName = (string?)entry.Attribute("DisplayName");
            (string? region, string? groupBy) = (typePattern, displayName) switch
            {
                ("xUnit.net Test Classes", "Fields" or "Constructors" or "Teardown Methods") => ("Setup/Teardown", null),
                ("NUnit Test Fixtures", "Setup/Teardown Methods") => ("Setup/Teardown", null),
                ("Default Pattern", "Public Delegates") => ("Delegates", null),
                ("Default Pattern", "Public Enums") => ("${0} enum", "Name"),
                ("Default Pattern", "Interface Implementations") => ("${0} Members", "ImplementsInterface"),
                ("Default Pattern", "Nested Types") => ("Nested type: ${0}", "Name"),
                _ => (null, null),
            };
            if (region is not null)
            {
                XElement wrapper = new(nameSpace + "Region", new XAttribute("Name", region));
                if ((string?)entry.Attribute("Priority") is { } priority)
                {
                    wrapper.SetAttributeValue("Priority", priority);
                    entry.Attribute("Priority")!.Remove();
                }
                if (groupBy is not null)
                {
                    XElement key = new(nameSpace + groupBy);
                    if (groupBy == "ImplementsInterface")
                    {
                        key.SetAttributeValue("Immediate", "true");
                    }
                    wrapper.Add(new XElement(nameSpace + "Region.GroupBy", key));
                }
                entry.ReplaceWith(wrapper);
                wrapper.Add(entry);
            }
        }

        return document.ToString();
    }

    private static XDocument ReadXml(string xml)
    {
        using XmlReader reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreWhitespace = true,
            MaxCharactersInDocument = 2_000_000,
        });
        XDocument document = XDocument.Load(reader);
        if (document.Root is XElement root && root.Name.LocalName == "Patterns")
        {
            XNamespace nameSpace = NamespaceUri;
            XNamespace sourceNamespace = root.Name.Namespace;
            foreach (XElement element in root.DescendantsAndSelf().Where(element => element.Name.Namespace == sourceNamespace))
            {
                element.Name = nameSpace + element.Name.LocalName;
            }
            root.Name = nameSpace + "Patterns";
        }
        return document;
    }

    private readonly IReadOnlyList<Rule> rules;
    private readonly XmlMemberLayout? xml;

    private MemberLayout(IReadOnlyList<Rule> rules, XmlMemberLayout? xml = null)
    {
        this.rules = rules;
        this.xml = xml;
    }

    /// <summary>Reads XML member-layout rules or the earlier compact rule format. Malformed input is refused.</summary>
    public static bool TryRead(string text, out MemberLayout? layout, out string? why)
    {
        if (text.TrimStart().StartsWith('<'))
        {
            if (XmlMemberLayout.TryRead(text, out XmlMemberLayout? xmlLayout, out why))
            {
                layout = new MemberLayout([], xmlLayout);
                return true;
            }
            layout = null;
            return false;
        }

        List<Rule> rules = [];
        foreach (string line in text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length != 3)
            {
                layout = null;
                why = $"Rule '{line}' needs a match, an accessibility order, and name or keep, separated by |";
                return false;
            }
            string[] match = parts[0].Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            string[] order = parts[1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (match.Length == 0 || !Kinds.Contains(match[0], StringComparer.Ordinal)
                || match.Skip(1).Any(word => !Modifiers.Contains(word, StringComparer.Ordinal) && !Accessibilities.Contains(word, StringComparer.Ordinal))
                || match.Distinct(StringComparer.Ordinal).Count() != match.Length
                || order.Any(word => !Accessibilities.Contains(word, StringComparer.Ordinal))
                || order.Distinct(StringComparer.Ordinal).Count() != order.Length
                || parts[2] is not ("name" or "keep"))
            {
                layout = null;
                why = $"Rule '{line}' contains an unknown or repeated kind, modifier, accessibility, or sort order";
                return false;
            }
            rules.Add(new Rule(match[0], [.. match.Skip(1)], order, parts[2] == "name"));
        }
        layout = new MemberLayout(rules);
        why = null;
        return true;
    }

    /// <summary>The first matching rule and its order, or the unmatched group.</summary>
    internal Key KeyOf(MemberLayoutTypeFacts type, MemberLayoutDeclarationFacts member, int original)
    {
        if (xml is not null)
        {
            return xml.KeyOf(type, member, original);
        }
        string kind = CompactKindOf(member);
        if (kind.Length == 0)
        {
            return new Key(rules.Count, [], original);
        }
        for (int i = 0; i < rules.Count; i++)
        {
            Rule rule = rules[i];
            if ((rule.Kind == "any" || rule.Kind == kind)
                && (!rule.Match.Any(word => Accessibilities.Contains(word, StringComparer.Ordinal))
                    || rule.Match.Contains(member.Accessibility, StringComparer.Ordinal))
                && rule.Match.Where(word => !Accessibilities.Contains(word, StringComparer.Ordinal))
                    .All(word => (word == "static" && kind == "constant") || member.Modifiers.Contains(word)))
            {
                int rank = Array.IndexOf(rule.Access, member.Accessibility);
                return new Key(i, [FormattableString.Invariant($"{(rank < 0 ? rule.Access.Length : rank):D6}"), rule.Alphabetical ? member.Name : string.Empty], original);
            }
        }
        return new Key(rules.Count, [], original);
    }

    internal int UnmatchedFor(MemberLayoutTypeFacts type) => xml?.UnmatchedFor(type) ?? rules.Count;
    internal bool HasRegionsFor(MemberLayoutTypeFacts type) => xml?.HasRegionsFor(type) == true;
    internal bool RemovesRegionsFor(MemberLayoutTypeFacts type) => xml?.RemovesRegionsFor(type) == true;
    public bool RequiresSemanticModel => xml?.RequiresSemanticModel == true;
    internal bool KeepsAttributedTypes => xml is null;

    private static string CompactKindOf(MemberLayoutDeclarationFacts member) => member.Kind switch
    {
        "Constant" => "constant",
        "Field" => "field",
        "Constructor" => "constructor",
        "Property" or "Indexer" => "property",
        "Method" => "method",
        "Event" => "event",
        "Type" or "Delegate" or "Enum" => "type",
        _ => "",
    };

    private sealed record Rule(string Kind, string[] Match, string[] Access, bool Alphabetical);

    internal readonly record struct Key(int Group, string[] Sort, int Original, string? Region = null) : IComparable<Key>
    {
        public int CompareTo(Key other)
        {
            int group = Group.CompareTo(other.Group);
            if (group != 0)
            {
                return group;
            }
            for (int i = 0; i < Math.Min(Sort.Length, other.Sort.Length); i++)
            {
                int sorted = string.Compare(Sort[i], other.Sort[i], StringComparison.Ordinal);
                if (sorted != 0)
                {
                    return sorted;
                }
            }
            int length = Sort.Length.CompareTo(other.Sort.Length);
            return length != 0 ? length : Original.CompareTo(other.Original);
        }
    }
}
