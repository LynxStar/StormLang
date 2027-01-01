using System;
using System.Collections.Generic;
using System.Linq;
using Storm.SourceGenerator.IR;

namespace Storm.SourceGenerator.Emit;

public static partial class ParserEmitter
{
    // Lowering creates fresh expression instances for the shared prefix and each tail.
    // Keep the target rule's capture names/types, but feed them from those parsed instances.
    private sealed record InlineArmProjection(string TypeName, IReadOnlyList<NodeSlot> Slots, RuleRefIR? PrefixReference);

    private static InlineArmProjection ProjectInlineArm(CapturePlan.NodeShape row, InlineBlockIR block, InlineArmIR arm, Func<ExpressionIR, ExpressionIR> resolve)
    {
        var alternative = row.Alternative;
        var body = SequenceElements(alternative.Expression);
        var binding = block.Bindings[arm];
        var nominal = binding.ByReference ? (RuleRefIR)body[0] : null;
        var map = new Dictionary<ExpressionIR, ExpressionIR>();
        if(nominal == null)
        {
            MapExpressions(body.Take(binding.Count).ToList(), block.PrefixElements, map);
        }

        MapExpressions(body.Skip(binding.Count).ToList(), SequenceElements(arm.TailExpression), map);
        ResolveAll(map, resolve);
        return new InlineArmProjection(row.TypeName, ProjectSlots(row, map), nominal);
    }

    private static InlineArmProjection ProjectInlinePrefix(CapturePlan.NodeShape row, InlineBlockIR block, Func<ExpressionIR, ExpressionIR> resolve)
    {
        var alternative = row.Alternative;
        var map = new Dictionary<ExpressionIR, ExpressionIR>();
        MapExpressions(SequenceElements(alternative.Expression), block.PrefixElements, map);
        ResolveAll(map, resolve);
        return new InlineArmProjection(row.TypeName, ProjectSlots(row, map), null);
    }

    private static List<NodeSlot> ProjectSlots(CapturePlan.NodeShape row, Dictionary<ExpressionIR, ExpressionIR> map)
    {
        // Remap only source identities, including those inside group structs.
        Capture project(Capture member)
        {
            return member with
            {
                Source = member.Source != null && map.TryGetValue(member.Source, out var parsed) ? parsed : member.Source,
                Group = member.Group is { } group ? group with { Fields = group.Fields.Select(project).ToList() } : null,
            };
        }

        return row.Slots.Select(slot => new NodeSlot(project(slot.Member))).ToList();
    }

    private static void ResolveAll(Dictionary<ExpressionIR, ExpressionIR> map, Func<ExpressionIR, ExpressionIR> resolve)
    {
        foreach(var original in map.Keys.ToList())
        {
            map[original] = resolve(map[original]);
        }
    }

    private static IReadOnlyList<ExpressionIR> SequenceElements(ExpressionIR expression)
    {
        return expression is SequenceIR sequence ? sequence.Elements : [expression];
    }

    private static void MapExpressions(IReadOnlyList<ExpressionIR> original, IReadOnlyList<ExpressionIR> parsed, Dictionary<ExpressionIR, ExpressionIR> map)
    {
        if(original.Count != parsed.Count)
        {
            throw new InvalidOperationException("An admitted inline prefix must preserve its expression structure.");
        }

        for(var i = 0; i < original.Count; i++)
        {
            map[original[i]] = parsed[i];
            MapExpressions(ExpressionChildren(original[i]), ExpressionChildren(parsed[i]), map);
        }
    }

    private static IReadOnlyList<ExpressionIR> ExpressionChildren(ExpressionIR expression)
    {
        return expression switch
        {
            SequenceIR sequence => sequence.Elements,
            AlternationIR alternation => alternation.Alternatives,
            OptionalIR optional => [optional.Inner],
            ZeroOrMoreIR repetition => [repetition.Inner],
            OneOrMoreIR repetition => [repetition.Inner],
            _ => Array.Empty<ExpressionIR>(),
        };
    }

    private static Frame MergeInlineFrames(IEnumerable<Frame> frames, HashSet<ExpressionIR> prefixSources, string groupPrefix)
    {
        var merged = new Frame(null);
        var groupIndex = 0;
        foreach(var frame in frames)
        {
            foreach(var group in frame.Groups.Where(group => prefixSources.Contains(group.Key)))
            {
                foreach(var plan in group.Value)
                {
                    if(!merged.Groups.TryGetValue(group.Key, out var plans))
                    {
                        plans = new List<GroupPlan>();
                        merged.Groups[group.Key] = plans;
                    }

                    plans.Add(plan with { Prefix = groupPrefix + groupIndex++ });
                }
            }

            foreach(var slot in frame.Slots)
            {
                merged.Slots.Add(slot);
            }

            foreach(var source in prefixSources)
            {
                foreach(var feed in frame.FeedsOf(source))
                {
                    merged.Feed(source, feed);
                }
            }
        }

        return merged;
    }
}