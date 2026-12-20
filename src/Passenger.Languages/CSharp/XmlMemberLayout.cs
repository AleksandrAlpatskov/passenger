using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Passenger.Languages;

namespace Passenger.Languages.CSharp;

internal sealed class XmlMemberLayout
{
    private static readonly XNamespace Namespace = MemberLayout.NamespaceUri;
    private readonly TypePattern[] patterns;

    private XmlMemberLayout(TypePattern[] patterns, bool requiresSemanticModel)
    {
        this.patterns = patterns;
        RequiresSemanticModel = requiresSemanticModel;
    }

    public bool RequiresSemanticModel { get; }

    public bool HasRegionsFor(MemberLayoutTypeFacts type) =>
        PatternFor(type)?.Entries.Any(entry => entry.Region is not null) == true;

    public bool RemovesRegionsFor(MemberLayoutTypeFacts type) =>
        PatternFor(type)?.RemoveRegions == true;

    public static bool TryRead(string text, out XmlMemberLayout? layout, out string? why)
    {
        XDocument document;
        try
        {
            using XmlReader reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 2_000_000,
            });
            document = XDocument.Load(reader);
        }
        catch (XmlException error)
        {
            layout = null;
            why = $"Invalid XML: {error.Message}";
            return false;
        }

        if (document.Root is not XElement root)
        {
            layout = null;
            why = "The XML document needs a Patterns root";
            return false;
        }
        if (root.Name.LocalName == "Patterns")
        {
            XNamespace sourceNamespace = root.Name.Namespace;
            foreach (XElement element in root.DescendantsAndSelf().Where(element => element.Name.Namespace == sourceNamespace))
            {
                element.Name = Namespace + element.Name.LocalName;
            }
            root.Name = Namespace + "Patterns";
        }
        if (root.Name != Namespace + "Patterns")
        {
            layout = null;
            why = "The XML root must be Patterns";
            return false;
        }
        List<TypePattern> patterns = [];
        foreach (XElement element in document.Root.Elements())
        {
            if (element.Name != Namespace + "TypePattern")
            {
                layout = null;
                why = "Only TypePattern elements are supported inside Patterns";
                return false;
            }
            if (!TryPattern(element, out TypePattern? pattern, out why))
            {
                layout = null;
                return false;
            }
            patterns.Add(pattern!);
        }
        if (patterns.Count == 0)
        {
            layout = null;
            why = "Patterns must contain at least one TypePattern";
            return false;
        }
        bool requiresSemanticModel = root.DescendantsAndSelf().Any(element =>
            element.Name == Namespace + "ImplementsInterface"
            || element.Name == Namespace + "HasAttribute"
                && bool.TryParse((string?)element.Attribute("Inherited"), out bool inherited) && inherited);
        layout = new XmlMemberLayout([.. patterns], requiresSemanticModel);
        why = null;
        return true;
    }

    public MemberLayout.Key KeyOf(MemberLayoutTypeFacts type, MemberLayoutDeclarationFacts member, int original)
    {
        TypePattern? pattern = PatternFor(type);
        if (pattern is null)
        {
            return new MemberLayout.Key(0, [], original);
        }
        for (int i = 0; i < pattern.Entries.Length; i++)
        {
            Entry entry = pattern.Entries[i];
            if (entry.Matches(type, member))
            {
                string? group = entry.GroupBy switch
                {
                    "Name" => member.Name,
                    "ImplementsInterface" => ImplementedNameOf(member, entry.GroupByImmediate),
                    _ => null,
                };
                string[] sorts = group is null
                    ? [.. entry.Sort.Select(sort => sort(type, member))]
                    : [group, .. entry.Sort.Select(sort => sort(type, member))];
                string? region = entry.Region?.Replace("${0}", group ?? string.Empty, StringComparison.Ordinal)
                    .Replace("{0}", group ?? string.Empty, StringComparison.Ordinal);
                return new MemberLayout.Key(i, sorts, original, region);
            }
        }
        return new MemberLayout.Key(pattern.Entries.Length, [], original);
    }

    public int UnmatchedFor(MemberLayoutTypeFacts type) =>
        PatternFor(type)?.Entries.Length ?? 0;

    private TypePattern? PatternFor(MemberLayoutTypeFacts type) => patterns
        .Select((pattern, index) => (pattern, index))
        .Where(pair => pair.pattern.Matches(type))
        .OrderByDescending(pair => pair.pattern.Priority)
        .ThenBy(pair => pair.index)
        .Select(pair => pair.pattern)
        .FirstOrDefault();

    private static bool TryPattern(XElement element, out TypePattern? pattern, out string? why)
    {
        pattern = null;
        if (!AttributesAre(element, ["DisplayName", "Priority", "RemoveRegions"], out why)
            || !Optional(element, "RemoveRegions", out string? removeRegions, out why)
            || !PriorityOf(element, out int priority, out why))
        {
            return false;
        }
        if (removeRegions is not (null or "All"))
        {
            why = "RemoveRegions must be All when specified";
            return false;
        }
        XElement? matchElement = null;
        List<XElement> contentElements = [];
        foreach (XElement child in element.Elements())
        {
            if (child.Name == Namespace + "TypePattern.Match" && matchElement is null)
            {
                matchElement = child;
            }
            else if (child.Name == Namespace + "Entry")
            {
                contentElements.Add(child);
            }
            else if (child.Name == Namespace + "Region")
            {
                contentElements.Add(child);
            }
            else
            {
                why = $"Unsupported element '{child.Name.LocalName}' in TypePattern";
                return false;
            }
        }
        Func<MemberLayoutTypeFacts, MemberLayoutDeclarationFacts?, bool> matches = static (_, _) => true;
        if (matchElement is not null)
        {
            if (matchElement.Elements().Count() != 1
                || !TryMatch(matchElement.Elements().Single(), out matches, out why))
            {
                why ??= "TypePattern.Match must contain exactly one supported match expression";
                return false;
            }
        }
        List<Entry> entries = [];
        foreach (XElement contentElement in contentElements)
        {
            if (contentElement.Name == Namespace + "Entry")
            {
                if (!TryEntry(contentElement, out Entry? entry, out why))
                {
                    return false;
                }
                entries.Add(entry!);
            }
            else
            {
                if (!TryRegion(contentElement, out IReadOnlyList<Entry>? regionEntries, out why))
                {
                    return false;
                }
                entries.AddRange(regionEntries!);
            }
        }
        pattern = new TypePattern(priority, removeRegions == "All", (type) => matches(type, null),
            [.. entries.Select((entry, index) => (entry, index))
                .OrderByDescending(item => item.entry.Priority)
                .ThenBy(item => item.entry.CatchAll ? 1 : 0)
                .ThenBy(item => item.index)
                .Select(item => item.entry)]);
        why = null;
        return true;
    }

    private static bool TryRegion(XElement element, out IReadOnlyList<Entry>? entries, out string? why)
    {
        entries = null;
        if (!AttributesAre(element, ["Name", "Priority"], out why)
            || !Required(element, "Name", out string name, out why)
            || !PriorityOf(element, out int priority, out why))
        {
            return false;
        }
        XElement? groupByElement = null;
        List<XElement> entryElements = [];
        foreach (XElement child in element.Elements())
        {
            if (child.Name == Namespace + "Region.GroupBy" && groupByElement is null)
            {
                groupByElement = child;
            }
            else if (child.Name == Namespace + "Entry")
            {
                entryElements.Add(child);
            }
            else
            {
                why = $"Unsupported element '{child.Name.LocalName}' in Region";
                return false;
            }
        }
        string? groupBy = null;
        bool groupByImmediate = false;
        if (groupByElement is not null)
        {
            if (groupByElement.Elements().Count() != 1
                || !AttributesAre(groupByElement, [], out why)
                || !GroupByOf(groupByElement.Elements().Single(), out groupBy, out groupByImmediate, out why))
            {
                why ??= "Region.GroupBy must contain exactly one supported grouping key";
                return false;
            }
        }
        List<Entry> parsed = [];
        foreach (XElement entryElement in entryElements)
        {
            if (!TryEntry(entryElement, out Entry? entry, out why))
            {
                return false;
            }
            if (entry!.Region is not null || entry.GroupBy is not null)
            {
                why = "An Entry inside a Region cannot declare Region or GroupBy";
                return false;
            }
            parsed.Add(entry with
            {
                Priority = entryElement.Attribute("Priority") is null ? priority : entry.Priority,
                Region = name,
                GroupBy = groupBy,
                GroupByImmediate = groupByImmediate,
            });
        }
        entries = parsed;
        why = null;
        return true;
    }

    private static bool TryEntry(XElement element, out Entry? entry, out string? why)
    {
        entry = null;
        if (!AttributesAre(element, ["DisplayName", "Priority", "Region", "GroupBy"], out why)
            || !PriorityOf(element, out int priority, out why)
            || !Optional(element, "Region", out string? region, out why)
            || !Optional(element, "GroupBy", out string? groupBy, out why))
        {
            return false;
        }
        if (region is { Length: 0 } || region?.Any(char.IsControl) == true
            || groupBy is not (null or "Name" or "ImplementsInterface")
            || (groupBy is not null && region is null)
            || (region?.Contains("{0}", StringComparison.Ordinal) == true && groupBy is null))
        {
            why = "Region must contain printable text; GroupBy must be Name or ImplementsInterface";
            return false;
        }
        XElement? matchElement = null;
        XElement? sortElement = null;
        foreach (XElement child in element.Elements())
        {
            if (child.Name == Namespace + "Entry.Match" && matchElement is null)
            {
                matchElement = child;
            }
            else if (child.Name == Namespace + "Entry.SortBy" && sortElement is null)
            {
                sortElement = child;
            }
            else
            {
                why = $"Unsupported element '{child.Name.LocalName}' in Entry";
                return false;
            }
        }
        Func<MemberLayoutTypeFacts, MemberLayoutDeclarationFacts?, bool> matches = static (_, _) => true;
        if (matchElement is not null
            && (matchElement.Elements().Count() != 1
                || !TryMatch(matchElement.Elements().Single(), out matches, out why)))
        {
            why ??= "Entry.Match must contain exactly one supported match expression";
            return false;
        }
        List<Func<MemberLayoutTypeFacts, MemberLayoutDeclarationFacts, string>> sorts = [];
        if (sortElement is not null)
        {
            foreach (XElement sort in sortElement.Elements())
            {
                if (!TrySort(sort, out Func<MemberLayoutTypeFacts, MemberLayoutDeclarationFacts, string>? key, out why))
                {
                    return false;
                }
                sorts.Add(key!);
            }
        }
        entry = new Entry(priority, matches, [.. sorts], region, groupBy, false, matchElement is null);
        why = null;
        return true;
    }

    private static bool TryMatch(XElement element, out Func<MemberLayoutTypeFacts, MemberLayoutDeclarationFacts?, bool> matches, out string? why)
    {
        matches = static (_, _) => false;
        why = null;
        switch (element.Name.LocalName)
        {
            case "And":
            case "Or":
            {
                Func<MemberLayoutTypeFacts, MemberLayoutDeclarationFacts?, bool>[] children = [];
                foreach (XElement child in element.Elements())
                {
                    if (!TryMatch(child, out Func<MemberLayoutTypeFacts, MemberLayoutDeclarationFacts?, bool> parsed, out why))
                    {
                        return false;
                    }
                    children = [.. children, parsed];
                }
                if (children.Length == 0 || !AttributesAre(element, [], out why))
                {
                    why ??= $"{element.Name.LocalName} must contain match expressions";
                    return false;
                }
                matches = element.Name.LocalName == "And"
                    ? (type, member) => children.All(child => child(type, member))
                    : (type, member) => children.Any(child => child(type, member));
                return true;
            }
            case "Not":
            {
                if (element.Elements().Count() != 1
                    || !AttributesAre(element, [], out why)
                    || !TryMatch(element.Elements().Single(), out Func<MemberLayoutTypeFacts, MemberLayoutDeclarationFacts?, bool> child, out why))
                {
                    why ??= "Not must contain exactly one match expression";
                    return false;
                }
                matches = (type, member) => !child(type, member);
                return true;
            }
            case "Kind":
            {
                if (!AttributesAre(element, ["Is"], out why) || !Required(element, "Is", out string kind, out why) || element.HasElements)
                {
                    why ??= "Kind requires an Is value and no child elements";
                    return false;
                }
                matches = (type, member) => KindIs(type.Declaration, member, kind);
                return true;
            }
            case "HasAttribute":
            {
                if (!AttributesAre(element, ["Name", "Inherited"], out why)
                    || !Required(element, "Name", out string name, out why)
                    || !OptionalBoolean(element, "Inherited", out bool inherited, out why)
                    || element.HasElements)
                {
                    why ??= "HasAttribute requires a Name and no child elements";
                    return false;
                }
                matches = (type, member) => HasAttribute(member ?? type.Declaration, name, inherited);
                return true;
            }
            case "HasMember":
            {
                if (element.Elements().Count() != 1
                    || !AttributesAre(element, [], out why)
                    || !TryMatch(element.Elements().Single(),
                        out Func<MemberLayoutTypeFacts, MemberLayoutDeclarationFacts?, bool> child, out why))
                {
                    why ??= "HasMember must contain exactly one match expression";
                    return false;
                }
                matches = (type, _) => type.Members.Any(member => child(type, member));
                return true;
            }
            case "Static":
            case "Readonly":
            {
                if (!AttributesAre(element, [], out why) || element.HasElements)
                {
                    why ??= $"{element.Name.LocalName} takes no attributes or child elements";
                    return false;
                }
                string modifier = element.Name.LocalName.ToLowerInvariant();
                matches = (_, member) => member?.Modifiers.Contains(modifier) == true;
                return true;
            }
            case "Access":
            {
                if (!AttributesAre(element, ["Is"], out why) || !Required(element, "Is", out string access, out why) || element.HasElements)
                {
                    why ??= "Access requires an Is value and no child elements";
                    return false;
                }
                matches = (type, member) => string.Equals(
                    NormalizeAccessibility((member ?? type.Declaration).Accessibility),
                    NormalizeAccessibility(access),
                    StringComparison.OrdinalIgnoreCase);
                return true;
            }
            case "ImplementsInterface":
            {
                if (!AttributesAre(element, ["Name", "Immediate"], out why)
                    || !OptionalBoolean(element, "Immediate", out bool immediate, out why)
                    || !Optional(element, "Name", out string? name, out why)
                    || element.HasElements)
                {
                    why ??= "ImplementsInterface takes an optional Name and Immediate value";
                    return false;
                }
                matches = (type, member) => Implements(member ?? type.Declaration, name, immediate);
                return true;
            }
            default:
                why = $"Unsupported match expression '{element.Name.LocalName}'";
                return false;
        }
    }

    private static bool TrySort(XElement element, out Func<MemberLayoutTypeFacts, MemberLayoutDeclarationFacts, string>? sort, out string? why)
    {
        sort = null;
        why = null;
        if (element.Name == Namespace + "Name")
        {
            if (!AttributesAre(element, [], out why) || element.HasElements)
            {
                why ??= "Name takes no attributes or child elements";
                return false;
            }
            sort = (_, member) => member.Name;
            return true;
        }
        if (element.Name == Namespace + "Readonly" || element.Name == Namespace + "Static")
        {
            if (!AttributesAre(element, [], out why) || element.HasElements)
            {
                why ??= $"{element.Name.LocalName} takes no attributes or child elements";
                return false;
            }
            string modifier = element.Name.LocalName.ToLowerInvariant();
            sort = (_, member) => member.Modifiers.Contains(modifier) ? "0" : "1";
            return true;
        }
        if (element.Name == Namespace + "ImplementsInterface")
        {
            if (!AttributesAre(element, ["Immediate"], out why)
                || !OptionalBoolean(element, "Immediate", out bool immediate, out why)
                || element.HasElements)
            {
                why ??= "ImplementsInterface takes an optional Immediate value";
                return false;
            }
            sort = (_, member) => ImplementedNameOf(member, immediate);
            return true;
        }
        if (element.Name == Namespace + "Access")
        {
            if (!AttributesAre(element, ["Order"], out why) || element.HasElements)
            {
                why ??= "Access takes an optional Order value and no child elements";
                return false;
            }
            string[] order = element.Attribute("Order") is { } orderAttribute
                ? orderAttribute.Value.Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                : ["Private", "PrivateProtected", "Protected", "Internal", "ProtectedInternal", "Public"];
            string[] normalizedOrder = [.. order.Select(NormalizeAccessibility)];
            string[] accessibilities = ["Private", "PrivateProtected", "Protected", "Internal", "ProtectedInternal", "Public"];
            if (order.Length == 0
                || normalizedOrder.Any(access => !accessibilities.Contains(access, StringComparer.OrdinalIgnoreCase))
                || normalizedOrder.Distinct(StringComparer.OrdinalIgnoreCase).Count() != order.Length)
            {
                why = "Access.Order contains an unknown or repeated accessibility";
                return false;
            }
            sort = (_, member) =>
            {
                string access = NormalizeAccessibility(member.Accessibility);
                int rank = Array.FindIndex(normalizedOrder, candidate => string.Equals(candidate, access, StringComparison.OrdinalIgnoreCase));
                return (rank < 0 ? order.Length : rank).ToString("D6", CultureInfo.InvariantCulture);
            };
            return true;
        }
        if (element.Name == Namespace + "Kind")
        {
            if (!AttributesAre(element, [], out why))
            {
                return false;
            }
            XElement? order = element.Elements().SingleOrDefault();
            if (element.Elements().Count() != 1 || order?.Name != Namespace + "Kind.Order"
                || !AttributesAre(order, [], out why))
            {
                why ??= "Kind sorting requires one Kind.Order";
                return false;
            }
            List<string> kinds = [];
            foreach (XElement child in order.Elements())
            {
                if (child.Name != Namespace + "DeclarationKind" || child.HasElements || child.HasAttributes)
                {
                    why = "Kind.Order contains an unsupported declaration kind";
                    return false;
                }
                kinds.Add(child.Value.Trim());
            }
            if (kinds.Count == 0 || kinds.Distinct(StringComparer.Ordinal).Count() != kinds.Count
                || kinds.Any(kind => kind is not ("Constant" or "Field" or "Constructor" or "Method" or "Property" or "Indexer" or "Event" or "Type" or "Delegate" or "Enum")))
            {
                why = "Kind.Order contains an unknown or repeated declaration kind";
                return false;
            }
            sort = (_, member) =>
            {
                int rank = kinds.IndexOf(member.Kind);
                return (rank < 0 ? kinds.Count : rank).ToString("D6", CultureInfo.InvariantCulture);
            };
            return true;
        }
        why = $"Unsupported sort key '{element.Name.LocalName}'";
        return false;
    }

    private static bool GroupByOf(XElement element, out string? groupBy, out bool immediate, out string? why)
    {
        groupBy = null;
        immediate = false;
        if (element.Name == Namespace + "Name")
        {
            if (!AttributesAre(element, [], out why) || element.HasElements)
            {
                why ??= "Name takes no attributes or child elements";
                return false;
            }
            groupBy = "Name";
            return true;
        }
        if (element.Name == Namespace + "ImplementsInterface")
        {
            if (!AttributesAre(element, ["Immediate"], out why)
                || !OptionalBoolean(element, "Immediate", out immediate, out why)
                || element.HasElements)
            {
                why ??= "ImplementsInterface takes an optional Immediate value";
                return false;
            }
            groupBy = "ImplementsInterface";
            return true;
        }
        why = $"Unsupported grouping key '{element.Name.LocalName}'";
        return false;
    }

    private static bool PriorityOf(XElement element, out int priority, out string? why)
    {
        priority = 0;
        why = null;
        if (!Optional(element, "Priority", out string? value, out why))
        {
            return false;
        }
        if (value is not null && !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out priority))
        {
            why = $"'{value}' is not a valid Priority";
            return false;
        }
        return true;
    }

    private static bool AttributesAre(XElement element, string[] allowed, out string? why)
    {
        XAttribute? unknown = element.Attributes().FirstOrDefault(attribute => !attribute.IsNamespaceDeclaration && !allowed.Contains(attribute.Name.LocalName, StringComparer.Ordinal));
        if (unknown is not null)
        {
            why = $"Unsupported attribute '{unknown.Name.LocalName}' on {element.Name.LocalName}";
            return false;
        }
        why = null;
        return true;
    }

    private static bool Required(XElement element, string name, out string value, out string? why)
    {
        value = (string?)element.Attribute(name) ?? string.Empty;
        why = value.Length == 0 ? $"{element.Name.LocalName} requires a {name} value" : null;
        return why is null;
    }

    private static bool Optional(XElement element, string name, out string? value, out string? why)
    {
        value = (string?)element.Attribute(name);
        why = null;
        return true;
    }

    private static bool OptionalBoolean(XElement element, string name, out bool value, out string? why)
    {
        value = false;
        string? text = (string?)element.Attribute(name);
        if (text is null || bool.TryParse(text, out value))
        {
            why = null;
            return true;
        }
        why = $"'{text}' is not a valid {name} value";
        return false;
    }

    private static bool HasAttribute(MemberLayoutDeclarationFacts declaration, string name, bool inherited) =>
        declaration.Attributes.Any(attribute => AttributeNameIs(attribute, name))
        || inherited && declaration.SemanticAttributes.Any(attribute => AttributeNameIs(attribute, name));

    private static bool AttributeNameIs(string actual, string wanted)
    {
        actual = actual.Replace("global::", string.Empty, StringComparison.Ordinal);
        string actualWithSuffix = actual.EndsWith("Attribute", StringComparison.Ordinal) ? actual : actual + "Attribute";
        string wantedWithSuffix = wanted.EndsWith("Attribute", StringComparison.Ordinal) ? wanted : wanted + "Attribute";
        if (wanted.Contains(".", StringComparison.Ordinal))
        {
            return string.Equals(actual, wanted, StringComparison.Ordinal)
                || string.Equals(actualWithSuffix, wanted, StringComparison.Ordinal)
                || string.Equals(actual, wantedWithSuffix, StringComparison.Ordinal);
        }
        string actualShort = actual[(actual.LastIndexOf('.') + 1)..];
        string wantedShort = wanted[(wanted.LastIndexOf('.') + 1)..];
        return string.Equals(actualShort, wantedShort, StringComparison.Ordinal)
            || string.Equals(actualShort, wantedShort + "Attribute", StringComparison.Ordinal)
            || string.Equals(actualShort + "Attribute", wantedShort, StringComparison.Ordinal);
    }

    private static bool KindIs(MemberLayoutDeclarationFacts type, MemberLayoutDeclarationFacts? member, string kind)
    {
        if (member is null)
        {
            return string.Equals(type.Kind, kind, StringComparison.OrdinalIgnoreCase);
        }
        return string.Equals(member.Kind, kind, StringComparison.OrdinalIgnoreCase)
            || (kind.Equals("Member", StringComparison.OrdinalIgnoreCase) && member.Kind.Length != 0);
    }

    private static string NormalizeAccessibility(string access) => access.Replace("-", string.Empty, StringComparison.Ordinal);

    private static bool Implements(MemberLayoutDeclarationFacts declaration, string? name, bool immediate) =>
        declaration.InterfacesFor(immediate)
            .Any(implemented => name is null || TypeNameIs(implemented, name));

    private static bool TypeNameIs(string actual, string wanted)
    {
        actual = LayoutTypeName(actual);
        wanted = LayoutTypeName(wanted);
        return wanted.Contains(".", StringComparison.Ordinal)
            ? string.Equals(actual, wanted, StringComparison.Ordinal)
            : string.Equals(actual[(actual.LastIndexOf('.') + 1)..], wanted, StringComparison.Ordinal);
    }

    private static string LayoutTypeName(string value)
    {
        string name = value.Replace("global::", string.Empty, StringComparison.Ordinal);
        int generic = name.IndexOf('<');
        if (generic >= 0)
        {
            name = name[..generic];
        }
        int arity = name.IndexOf('`');
        return arity < 0 ? name : name[..arity];
    }

    private static string ImplementedNameOf(MemberLayoutDeclarationFacts member, bool immediate)
    {
        IReadOnlyList<string> interfaces = member.InterfacesFor(immediate);
        if (interfaces.Count != 0)
        {
            return interfaces[0];
        }
        return member.Name;
    }

    private sealed record TypePattern(int Priority, bool RemoveRegions,
        Func<MemberLayoutTypeFacts, bool> Match, Entry[] Entries)
    {
        public bool Matches(MemberLayoutTypeFacts type) => Match(type);
    }

    private sealed record Entry(int Priority, Func<MemberLayoutTypeFacts, MemberLayoutDeclarationFacts?, bool> Match,
        Func<MemberLayoutTypeFacts, MemberLayoutDeclarationFacts, string>[] Sort, string? Region, string? GroupBy,
        bool GroupByImmediate, bool CatchAll)
    {
        public bool Matches(MemberLayoutTypeFacts type, MemberLayoutDeclarationFacts member) =>
            Match(type, member);
    }
}
