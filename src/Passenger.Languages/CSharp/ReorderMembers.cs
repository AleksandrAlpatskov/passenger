using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Passenger.Languages;

namespace Passenger.Languages.CSharp;

/// <summary>Changes and whether a type or preferred order was left for safety.</summary>
public sealed record MemberReorderPlan(IReadOnlyList<TextChange> Changes, bool LeftForSafety);

/// <summary>Orders members without changing the order of field, event or property initializers.</summary>
public static class ReorderMembers
{
    /// <summary>Edits against the tree's text. Layout-sensitive or incomplete declarations are left as written.</summary>
    public static MemberReorderPlan Plan(SyntaxTree tree, MemberLayout layout, MemberLayoutSemantics? semantics = null)
    {
        if (CSharpParsing.DeepAt(tree) is not null)
        {
            return new([], true);
        }
        SourceText text = tree.GetText();
        List<TextChange> edits = [];
        bool left = false;
        List<TypeDeclarationSyntax> types = [.. tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>()];
        foreach (TypeDeclarationSyntax type in types.OrderByDescending(c => c.SpanStart))
        {
            if (type.Members.Count < 2)
            {
                continue;
            }
            if (type is not (ClassDeclarationSyntax or StructDeclarationSyntax)
                || type.ContainsDiagnostics
                || (layout.KeepsAttributedTypes && type.AttributeLists.Count != 0)
                || type is StructDeclarationSyntax { ParameterList: not null })
            {
                left = true;
                continue;
            }
            SyntaxList<MemberDeclarationSyntax> members = type.Members;
            MemberLayoutTypeFacts facts = CSharpMemberLayoutFacts.Of(type, semantics);
            bool hasRegions = layout.HasRegionsFor(facts);
            bool removesRegions = layout.RemovesRegionsFor(facts);
            bool readsRegions = hasRegions || removesRegions;
            if (type.ContainsDirectives && (!readsRegions || !RegionDirectivesAreMemberBoundaries(type, members, out _)))
            {
                left = true;
                continue;
            }
            TextSpan[] regionLines = readsRegions && RegionDirectivesAreMemberBoundaries(type, members, out TextSpan[] lines)
                ? lines : [];
            MemberLayout.Key[] keys = [.. members.Select((_, index) => layout.KeyOf(facts, facts.Members[index], index))];
            int unmatched = layout.UnmatchedFor(facts);
            int[] previous = new int[members.Count];
            int[] incoming = new int[members.Count];
            List<int>[] after = [.. members.Select(_ => new List<int>())];
            Array.Fill(previous, -1);
            int lastStatic = -1;
            int lastInstance = -1;
            int lastStorage = -1;
            int lastUnmatched = -1;
            for (int i = 0; i < members.Count; i++)
            {
                if (Initialized(members[i]))
                {
                    if (members[i].Modifiers.Any(SyntaxKind.StaticKeyword))
                    {
                        Link(lastStatic, i);
                        lastStatic = i;
                    }
                    else
                    {
                        Link(lastInstance, i);
                        lastInstance = i;
                    }
                }
                if (type is StructDeclarationSyntax && InstanceStorage(members[i]))
                {
                    Link(lastStorage, i);
                    lastStorage = i;
                }
                if (keys[i].Group == unmatched)
                {
                    Link(lastUnmatched, i);
                    lastUnmatched = i;
                }
            }
            PriorityQueue<int, MemberLayout.Key> ready = new();
            for (int i = 0; i < members.Count; i++)
            {
                if (incoming[i] == 0)
                {
                    ready.Enqueue(i, keys[i]);
                }
            }
            List<int> ordered = [];
            while (ready.TryDequeue(out int next, out _))
            {
                ordered.Add(next);
                foreach (int child in after[next])
                {
                    if (--incoming[child] == 0)
                    {
                        ready.Enqueue(child, keys[child]);
                    }
                }
            }
            if (!ordered.SequenceEqual(Enumerable.Range(0, members.Count).OrderBy(i => keys[i])))
            {
                left = true;
            }
            bool sameOrder = ordered.Select((item, index) => item == index).All(same => same);
            if (sameOrder && !hasRegions && regionLines.Length == 0)
            {
                continue;
            }
            TextSpan[] memberParts = [.. members.Select(member => member.FullSpan)];
            for (int i = 0; i < memberParts.Length; i++)
            {
                foreach (TextSpan region in regionLines)
                {
                    if (region.Start <= memberParts[i].End && memberParts[i].Start <= region.End)
                    {
                        memberParts[i] = TextSpan.FromBounds(
                            Math.Min(memberParts[i].Start, region.Start), Math.Max(memberParts[i].End, region.End));
                    }
                }
            }
            TextSpan span = TextSpan.FromBounds(memberParts.Min(part => part.Start), memberParts.Max(part => part.End));
            StringBuilder result = new();
            string lineBreak = LineBreakOf(text);
            string indentation = IndentationOf(text, members[0]);
            for (int position = 0; position < ordered.Count; position++)
            {
                int index = ordered[position];
                TextSpan part = memberParts[index];
                string original = text.ToString(part);
                List<TextChange> within = [.. edits.Where(e => part.Contains(e.Span))
                    .Concat(regionLines.Where(part.Contains).Select(region => new TextChange(region, string.Empty)))
                    .OrderByDescending(e => e.Span.Start)];
                foreach (TextChange edit in within)
                {
                    int start = edit.Span.Start - part.Start;
                    original = original.Remove(start, edit.Span.Length).Insert(start, edit.NewText ?? string.Empty);
                }
                string? region = keys[index].Region;
                string? nextRegion = position + 1 < ordered.Count ? keys[ordered[position + 1]].Region : null;
                if (region is not null && (position == 0 || keys[ordered[position - 1]].Region != region))
                {
                    result.Append(indentation).Append("#region ").Append(region).Append(lineBreak);
                }
                if (region is not null && nextRegion != region)
                {
                    original = original.TrimEnd(' ', '\t', '\r', '\n');
                }
                result.Append(original);
                if (region is not null && nextRegion != region)
                {
                    result.Append(lineBreak).Append(indentation).Append("#endregion").Append(lineBreak);
                }
            }
            string replacement = result.ToString();
            if (string.Equals(text.ToString(span), replacement, StringComparison.Ordinal))
            {
                continue;
            }
            edits.RemoveAll(e => span.Contains(e.Span));
            edits.Add(new TextChange(span, replacement));

            void Link(int before, int current)
            {
                if (before >= 0 && previous[current] != before)
                {
                    previous[current] = before;
                    after[before].Add(current);
                    incoming[current]++;
                }
            }
        }
        return new([.. edits.OrderBy(e => e.Span.Start)], left);
    }

    private static bool RegionDirectivesAreMemberBoundaries(TypeDeclarationSyntax type, SyntaxList<MemberDeclarationSyntax> members, out TextSpan[] lines)
    {
        SyntaxTrivia[] directives = [.. type.DescendantTrivia(descendIntoTrivia: true).Where(trivia => trivia.IsDirective)];
        if (directives.Any(trivia => !trivia.IsKind(SyntaxKind.RegionDirectiveTrivia) && !trivia.IsKind(SyntaxKind.EndRegionDirectiveTrivia)))
        {
            lines = [];
            return false;
        }
        if (directives.Any(trivia => members.Any(member => member.Span.Contains(trivia.Span))))
        {
            lines = [];
            return false;
        }
        lines = [.. directives.Select(directive =>
        {
            Microsoft.CodeAnalysis.Text.TextLine line = type.SyntaxTree.GetText().Lines.GetLineFromPosition(directive.SpanStart);
            return TextSpan.FromBounds(line.Start, line.EndIncludingLineBreak);
        }).Distinct()];
        return true;
    }

    private static string IndentationOf(SourceText text, MemberDeclarationSyntax member)
    {
        Microsoft.CodeAnalysis.Text.TextLine line = text.Lines.GetLineFromPosition(member.SpanStart);
        string indentation = text.ToString(TextSpan.FromBounds(line.Start, member.SpanStart));
        return indentation.All(character => character is ' ' or '\t') ? indentation : string.Empty;
    }

    private static string LineBreakOf(SourceText text)
    {
        string value = text.ToString();
        int carriageReturn = value.IndexOf('\r');
        int lineFeed = value.IndexOf('\n');
        if (carriageReturn >= 0 && carriageReturn + 1 < value.Length && value[carriageReturn + 1] == '\n')
        {
            return "\r\n";
        }
        return carriageReturn >= 0 && (lineFeed < 0 || carriageReturn < lineFeed) ? "\r" : "\n";
    }

    private static bool Initialized(MemberDeclarationSyntax member) => member switch
    {
        FieldDeclarationSyntax field when !field.Modifiers.Any(SyntaxKind.ConstKeyword) => field.Declaration.Variables.Any(v => v.Initializer is not null),
        EventFieldDeclarationSyntax field => field.Declaration.Variables.Any(v => v.Initializer is not null),
        PropertyDeclarationSyntax property => property.Initializer is not null,
        _ => false,
    };

    private static bool InstanceStorage(MemberDeclarationSyntax member) =>
        !member.Modifiers.Any(SyntaxKind.StaticKeyword) && member switch
        {
            FieldDeclarationSyntax field => !field.Modifiers.Any(SyntaxKind.ConstKeyword),
            EventFieldDeclarationSyntax => true,
            PropertyDeclarationSyntax => true,
            _ => false,
        };
}
