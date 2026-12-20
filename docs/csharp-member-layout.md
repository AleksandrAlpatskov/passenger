# C# member layout

Code Cleanup and explicit Save/Save All can reorder C# members when
**Reorder C# members on cleanup and save** is enabled in Settings → Editor →
File Layout → C#. The setting is off by default; autosave does not reorder.
The C# page puts this switch above a full-page XML editor. Paste either
`Patterns` document into **C# member layout rules**. Rider's namespace,
Passenger's `urn:passenger:member-reordering-patterns`, or no namespace at all
may be used; the namespace does not change how the rules work. The editor uses
Passenger's XML syntax colours, and starts with the default layout shown in Settings. Three
buttons replace the editor contents with Empty, Default, or Default with
regions. Editing the XML does not change any button state.
The built-in layouts sort ordinary methods by accessibility (private,
protected, then public) and name.

Passenger supports ordered `TypePattern`, `Entry`, and `Region` rules, their
`Priority` values, `And`/`Or`/`Not` matches, `Kind`, `HasAttribute`,
`HasMember`, `Static`, `Readonly`, `Access`, and `ImplementsInterface` matches.
`Region.GroupBy` accepts `Name` or `ImplementsInterface` and creates a separate
region for each matching value; `RemoveRegions="All"` replaces member-boundary
regions when cleanup runs. Sort keys include `Name`, `Readonly`, `Static`,
`Access Order="Private,Protected,Public"` (commas or spaces; an empty
`Access` uses private, private-protected, protected, internal,
protected-internal, public), `Kind`/`Kind.Order`, and
`ImplementsInterface`. An entry with `Entry.Match` uses only its declared sort
keys; if it has none, its members retain their relative order. A fallback entry
without `Entry.Match` uses only its declared sort keys; without any, its members
retain their relative order. A more-specific matching entry takes precedence
over that fallback. The first matching type pattern is selected by descending priority
and then document order. Within it, the first matching entry is selected by
descending priority and then document order, with an entry lacking
`Entry.Match` treated as a fallback; unmatched members follow configured
entries in their original order.

`HasAttribute Inherited="true"` includes attributes inherited through base
types and overridden members, respecting each attribute's
`AttributeUsage.Inherited`; the default is false and checks only attributes
written on the declaration. `ImplementsInterface` uses Roslyn's semantic model,
so it recognizes implicit and explicit implementations. For type matches,
`Immediate="true"` checks only interfaces directly listed by the type; otherwise
the full inherited interface set is checked. For member matches and sort keys,
`Immediate="true"` considers interface members declared on those directly
listed interfaces; otherwise it includes inherited interfaces too. Layout
checks that use these rules require the document's semantic model. Types with
directives other than member-boundary `#region`/`#endregion` directives are
left unchanged.

Initializer execution order and struct instance-storage order take precedence
over the requested layout. Partial types are reordered within each declaration
in its file; members in other partial declarations are not moved. Types with
syntax errors, records, interfaces, types with primary constructors, and text
too deeply nested to parse are also left unchanged. Nested types are considered
independently.
