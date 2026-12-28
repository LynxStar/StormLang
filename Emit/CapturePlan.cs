using System;
using System.Collections.Generic;
using System.Linq;
using Storm.SourceGenerator.IR;
using Cardinality = Storm.SourceGenerator.Frontend.StormFieldCardinality;

namespace Storm.SourceGenerator.Emit;

internal readonly record struct NodeSlot(Capture Member)
{
    internal ExpressionIR Source => Member.Source!;
    internal string Name => Member.Name;
    internal CaptureType Type => Member.Type;
    internal bool Appends => Member.IsList;
}

internal static partial class CapturePlan
{
    internal sealed record NodeShape(
        RuleAlternativeIR Alternative, InlineArmIR? Arm, string TypeName, int? Discriminator,
        List<Capture> Properties)
    {
        internal string TraitKey(string ruleName)
        {
            return $"{ruleName}.{Alternative.AlternativeName ?? EmittedNames.DefaultAlternative}";
        }

        internal IReadOnlyList<NodeSlot> Slots { get; } = Properties.Where(property => property.Source != null)
            .Select(property => new NodeSlot(property)).ToList();
    }

    // A shared class declares the union once. Each alternative still owns its own
    // source expressions, child order and forwarding decisions.
    internal sealed class RuleNodes
    {
        internal string BaseType { get; }
        internal bool Shared { get; }
        internal List<NodeShape> Rows { get; }
        internal IReadOnlyDictionary<RuleAlternativeIR, NodeShape> Ordinary { get; }
        internal IReadOnlyDictionary<InlineArmIR, NodeShape> Arms { get; }

        internal RuleNodes(RuleIR rule)
        {
            BaseType = EmittedNames.BaseNode(rule.Name);
            Shared = rule.Alternatives.All(alt => alt.AlternativeName == null && alt.Expression is not InlineBlockIR);
            Rows = Shared ? CollectNodeShapes(rule, BaseType) : Subtypes(rule).ToList();
            Ordinary = Rows.Where(row => row.Arm == null).ToDictionary(row => row.Alternative);
            Arms = Rows.Where(row => row.Arm != null).ToDictionary(row => row.Arm!);
        }

        private static IEnumerable<NodeShape> Subtypes(RuleIR rule)
        {
            foreach(var alt in rule.Alternatives)
            {
                if(alt.Expression is InlineBlockIR block)
                {
                    foreach(var arm in block.LeafArms())
                    {
                        var member = new Capture(PascalCase(arm.Label ?? arm.TargetRule.Name),
                            new CaptureType(CaptureKind.Rule, arm.TargetRule.Name, Cardinality.One), null, arm.Label);
                        yield return new NodeShape(alt, arm, EmittedNames.Subtype(rule.Name, arm.AlternativeName), null, [member]);
                    }
                }
                else
                {
                    var name = EmittedNames.Subtype(rule.Name, alt.AlternativeName);
                    yield return new NodeShape(alt, null, name, null, CollectProperties(alt, name));
                }
            }
        }
    }

    private static List<NodeShape> CollectNodeShapes(RuleIR rule, string nodeTypeName)
    {
        var shapes = new List<NodeShape>();
        var declarations = new Dictionary<(string Name, CaptureType Storage), string>();
        var usedNames = new HashSet<string>();
        var groupNames = new Dictionary<(int Index, string Shape), string>();
        for(var index = 0; index < rule.Alternatives.Count; index++)
        {
            string nameOf(int groupIndex, IReadOnlyList<Capture> fields)
            {
                var key = (groupIndex, GroupShape(fields));
                if(!groupNames.TryGetValue(key, out var name))
                {
                    name = "Group" + groupIndex;
                    if(groupNames.Values.Contains(name))
                    {
                        name += "Alternative" + (index + 1);
                    }

                    groupNames[key] = name;
                }

                return name;
            }

            var alternative = rule.Alternatives[index];
            var properties = CollectProperties(alternative, nodeTypeName, nameOf);
            for(var i = 0; i < properties.Count; i++)
            {
                var property = properties[i];
                var key = (property.Name, property.Type.Storage);
                if(!declarations.TryGetValue(key, out var name))
                {
                    name = EnsureUnique(property.Name, usedNames);
                    declarations[key] = name;
                }

                properties[i] = property with { Name = name };
            }

            shapes.Add(new NodeShape(alternative, null, nodeTypeName, rule.Alternatives.Count > 1 ? index : null, properties));
        }

        return shapes;
    }

    private static string GroupShape(IReadOnlyList<Capture> fields)
    {
        return string.Join(";", fields.Select(field => field.Group is { } group
            ? $"{field.Name}:{field.Type.Cardinality}({GroupShape(group.Fields)})"
            : $"{field.Name}:{field.Type.Kind}:{field.Type.Storage.Symbol}:{field.Type.Storage.Cardinality}"));
    }

    private static Cardinality Modifier(ExpressionIR expression)
    {
        return expression switch
        {
            OptionalIR => Cardinality.Optional,
            ZeroOrMoreIR => Cardinality.ZeroOrMore,
            OneOrMoreIR => Cardinality.OneOrMore,
            _ => Cardinality.One,
        };
    }

    private static List<Capture> CollectProperties(RuleAlternativeIR alt, string nodeTypeName,
        Func<int, IReadOnlyList<Capture>, string>? groupName = null)
    {
        var properties = new List<Capture>();
        var usedNames = new HashSet<string>();
        var groups = DetectAnonymousGroups(alt);
        var inGroupLabels = new HashSet<FieldLabelIR>(groups.SelectMany(group => group.Labels));
        var groupSequences = new HashSet<ExpressionIR>(groups.Select(group => group.Sequence));
        var repeatedRuleRefs = new HashSet<RuleRefIR>();
        var positions = new Dictionary<ExpressionIR, Position>();
        Locate(alt.Expression, positions, repeatedRuleRefs, false, Cardinality.One);

        // Allocate labels before generated names. The automatic list owns a reference
        // repeated directly, even if the reference itself was labelled.
        foreach(var label in alt.FieldLabels)
        {
            var expr = label.Expression;
            if(inGroupLabels.Contains(label) || (expr is RuleRefIR repeated && repeatedRuleRefs.Contains(repeated)))
            {
                continue;
            }

            var position = positions[expr];
            var source = Representative(expr, groupSequences);
            var cardinality = Modifier(expr);
            if(position.Repetition != Cardinality.One && expr is TokenRefIR or AlternationIR or RuleRefIR or OptionalIR)
            {
                cardinality = position.Repetition;
            }
            else if(position.Optional && expr is TokenRefIR or AlternationIR)
            {
                cardinality = Cardinality.Optional;
            }

            // A rule reference under an optional retains its historical non-nullable
            // declaration. Traversal still has to guard the absent value.
            var type = CaptureType.For(source, cardinality);
            var forwards = Forwards(expr, source, alt.FieldLabels, groupSequences, repeatedRuleRefs);
            properties.Add(new Capture(EnsureUnique(PascalCase(label.Label), usedNames), type, source, label.Label,
                IsChild: !forwards, MayBeAbsent: position.Optional));
        }

        foreach(var group in groups)
        {
            var fields = GroupFields(group.Sequence, group.Labels);
            var name = groupName?.Invoke(group.GroupIndex, fields) ?? "Group" + group.GroupIndex;
            var model = NameGroup(nodeTypeName + name, group.GroupIndex, fields);
            properties.Add(GroupMember(EnsureUnique(name, usedNames), model, group.Sequence, group.Modifier));
        }

        CollectUnlabeledProperties(alt.Expression, alt.FieldLabels, properties, usedNames, groupSequences);
        return properties.OrderBy(property => property.Source != null && positions.TryGetValue(property.Source, out var position)
            ? position.Order : int.MaxValue).ToList();
    }

    private readonly record struct Position(int Order, bool Optional, Cardinality Repetition);

    private static void Locate(ExpressionIR expr, Dictionary<ExpressionIR, Position> positions,
        HashSet<RuleRefIR> repeated, bool optional, Cardinality repetition)
    {
        if(positions.ContainsKey(expr))
        {
            return;
        }

        positions[expr] = new Position(positions.Count, optional, repetition);
        switch(expr)
        {
            case SequenceIR sequence:
                foreach(var element in sequence.Elements)
                {
                    Locate(element, positions, repeated, optional, repetition);
                }

                break;
            case AlternationIR alternation:
                foreach(var alternative in alternation.Alternatives)
                {
                    Locate(alternative, positions, repeated, optional, repetition);
                }

                break;
            case OptionalIR opt:
                Locate(opt.Inner, positions, repeated, true, repetition);
                break;
            case ZeroOrMoreIR or OneOrMoreIR:
                var inner = expr is ZeroOrMoreIR star ? star.Inner : ((OneOrMoreIR)expr).Inner;
                if(RepeatedRuleRef(inner) is { } reference)
                {
                    _ = repeated.Add(reference);
                }

                var count = expr is ZeroOrMoreIR || repetition == Cardinality.ZeroOrMore
                    ? Cardinality.ZeroOrMore : Cardinality.OneOrMore;
                Locate(inner, positions, repeated, optional || expr is ZeroOrMoreIR, count);
                break;
        }
    }

    internal static ExpressionIR? Representative(ExpressionIR labelled, ICollection<ExpressionIR> groupSequences)
    {
        return labelled switch
        {
            OptionalIR { Inner: SequenceIR group } when groupSequences.Contains(group) => group.Elements.OfType<RuleRefIR>().FirstOrDefault(),
            OptionalIR { Inner: SequenceIR sequence } => sequence.Elements.Any(element => element is RuleRefIR)
                ? sequence.Elements.OfType<RuleRefIR>().First()
                : sequence.Elements.FirstOrDefault(element => Leaf(element) is not (null or RuleRefIR)),
            OptionalIR optional => Leaf(optional.Inner),
            ZeroOrMoreIR { Inner: SequenceIR sequence } => ListRepresentative(sequence),
            OneOrMoreIR { Inner: SequenceIR sequence } => ListRepresentative(sequence),
            ZeroOrMoreIR zeroOrMore => Leaf(zeroOrMore.Inner),
            OneOrMoreIR oneOrMore => Leaf(oneOrMore.Inner),
            _ => Leaf(labelled),
        };
    }

    private static ExpressionIR? ListRepresentative(SequenceIR sequence)
    {
        return (ExpressionIR?)sequence.Elements.OfType<RuleRefIR>().FirstOrDefault() ?? sequence.Elements.OfType<TokenRefIR>().LastOrDefault();
    }

    private static ExpressionIR? Leaf(ExpressionIR expr)
    {
        return expr is TokenRefIR or RuleRefIR or StringLiteralIR or AlternationIR { IsTokenChoice: true } ? expr : null;
    }

    // A label on an optional or repeated group forwards a node that a capture inside the group holds -- a group struct's
    // field, or the reference's own label -- and only that capture yields it from Children(). The exception is a labelled
    // reference a repetition overwrites: it keeps only the last round, so the group's label is what holds every node.
    private static bool Forwards(ExpressionIR labelled, ExpressionIR? source, IReadOnlyList<FieldLabelIR> labels, ICollection<ExpressionIR> groupSequences, ICollection<RuleRefIR> repeatedRuleRefs)
    {
        var inner = labelled switch
        {
            OptionalIR optional => optional.Inner,
            ZeroOrMoreIR zeroOrMore => zeroOrMore.Inner,
            OneOrMoreIR oneOrMore => oneOrMore.Inner,
            _ => null,
        };

        return inner != null && source is RuleRefIR reference
            && (groupSequences.Contains(inner) || (FindLabel(reference, labels) != null && !repeatedRuleRefs.Contains(reference)));
    }

    internal static RuleRefIR? RepeatedRuleRef(ExpressionIR repetitionInner)
    {
        return repetitionInner switch
        {
            RuleRefIR ruleRef => ruleRef,
            SequenceIR sequence => sequence.Elements.OfType<RuleRefIR>().FirstOrDefault(),
            _ => null,
        };
    }

    private static void CollectUnlabeledProperties(ExpressionIR expr, IReadOnlyList<FieldLabelIR> labels,
        List<Capture> properties, HashSet<string> usedNames, HashSet<ExpressionIR> groupSequences)
    {
        if(FindLabel(expr, labels) != null)
        {
            CollectNestedProperties(expr, labels, properties, usedNames, groupSequences, repeated: false, fed: null);
            return;
        }

        if(expr is SequenceIR sequence)
        {
            foreach(var element in sequence.Elements)
            {
                CollectUnlabeledProperties(element, labels, properties, usedNames, groupSequences);
            }

            return;
        }

        var inner = expr switch
        {
            OptionalIR optional => optional.Inner,
            ZeroOrMoreIR star => star.Inner,
            OneOrMoreIR plus => plus.Inner,
            _ => null,
        };
        if(inner != null && groupSequences.Contains(inner))
        {
            return;
        }

        var source = inner is SequenceIR seq ? ListRepresentative(seq) : inner ?? expr;
        if(source is TokenRefIR or RuleRefIR)
        {
            var name = source is TokenRefIR token ? TokenName(token) : ((RuleRefIR)source).Rule.Name;
            var type = CaptureType.For(source, Modifier(expr));
            var property = EnsureUnique(PascalCase(name) + (type.IsList ? "s" : ""), usedNames);
            var forwards = type.IsNullable && source is RuleRefIR && FindLabel(source, labels) != null;
            properties.Add(new Capture(property, type, source, IsChild: !forwards));
        }

        if(inner != null)
        {
            CollectNestedProperties(inner, labels, properties, usedNames, groupSequences, expr is not OptionalIR, source);
        }
    }

    private static void CollectNestedProperties(
        ExpressionIR expr,
        IReadOnlyList<FieldLabelIR> labels,
        List<Capture> properties,
        HashSet<string> usedNames,
        HashSet<ExpressionIR> groupSequences,
        bool repeated,
        ExpressionIR? fed)
    {
        var labelled = labels.Any(label => ReferenceEquals(label.Expression, expr));
        var inner = expr switch
        {
            OptionalIR optional => optional.Inner,
            ZeroOrMoreIR zeroOrMore => zeroOrMore.Inner,
            OneOrMoreIR oneOrMore => oneOrMore.Inner,
            _ => null,
        };

        if(inner != null)
        {
            if(groupSequences.Contains(inner))
            {
                return;
            }

            var repeats = repeated || expr is not OptionalIR;
            var representative = labelled
                ? Representative(expr, groupSequences)
                : expr is OptionalIR ? UnlabelledReference(inner, labels) : RepeatedRuleRef(inner);
            if(!labelled && representative is RuleRefIR reference && reference != fed)
            {
                properties.Add(NestedReferenceProperty(reference, repeats, usedNames));
            }

            CollectNestedProperties(inner, labels, properties, usedNames, groupSequences, repeats, representative ?? fed);
            return;
        }

        if(labelled)
        {
            return;
        }

        switch(expr)
        {
            case SequenceIR sequence:
                foreach(var element in sequence.Elements)
                {
                    CollectNestedProperties(element, labels, properties, usedNames, groupSequences, repeated, fed);
                }

                break;

            case RuleRefIR reference when reference != fed:
                properties.Add(NestedReferenceProperty(reference, repeated, usedNames));
                break;
        }
    }

    private static RuleRefIR? UnlabelledReference(ExpressionIR optionalInner, IReadOnlyList<FieldLabelIR> labels)
    {
        var candidates = optionalInner is SequenceIR sequence ? sequence.Elements : [optionalInner];

        return candidates.OfType<RuleRefIR>().FirstOrDefault(reference => !labels.Any(label => ReferenceEquals(label.Expression, reference)));
    }

    private static Capture NestedReferenceProperty(RuleRefIR reference, bool repeated, HashSet<string> usedNames)
    {
        var name = EnsureUnique(PascalCase(reference.Rule.Name) + (repeated ? "s" : ""), usedNames);
        return new Capture(name, CaptureType.For(reference, repeated ? Cardinality.ZeroOrMore : Cardinality.Optional), reference);
    }

    /// <summary>Unlabelled literals keep their friendly names even when their token kinds are disambiguated.</summary>
    private static string TokenName(TokenRefIR tokenRef)
    {
        if(tokenRef.Text is { } text)
        {
            return EmittedNames.LiteralStem(text);
        }

        return tokenRef.Token.IsSynthetic ? tokenRef.Token.DisplayName : tokenRef.Token.Name;
    }

    internal static string PascalCase(string name)
    {
        return string.IsNullOrEmpty(name) ? "Value" : char.ToUpperInvariant(name[0]) + name.Substring(1);
    }

    internal static string EnsureUnique(string name, HashSet<string> usedNames)
    {
        var candidate = name;
        var suffix = 2;
        while(!usedNames.Add(candidate))
        {
            candidate = name + suffix;
            suffix++;
        }

        return candidate;
    }
}