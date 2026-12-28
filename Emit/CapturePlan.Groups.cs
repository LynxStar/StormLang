using System.Collections.Generic;
using System.Linq;
using Storm.SourceGenerator.IR;
using Cardinality = Storm.SourceGenerator.Frontend.StormFieldCardinality;

namespace Storm.SourceGenerator.Emit;

/// <summary>
/// The repetition or optional modifier applied to an anonymous group in a grammar
/// rule. Controls the C# property type projected onto the parent node: a scalar
/// group struct (<see cref="None"/>), a nullable group struct (<see cref="Optional"/>),
/// or an <c>ImmutableArray</c> of group structs (<see cref="ZeroOrMore"/> / <see cref="OneOrMore"/>).
/// </summary>
internal enum GroupModifier
{
    None,
    Optional,
    ZeroOrMore,
    OneOrMore,
}

/// <summary>
/// Describes a single anonymous group discovered within a rule alternative: the
/// group's body sequence, the modifier applied to it, its zero-based left-to-right
/// index among the alternative's anonymous groups, and the field labels declared
/// inside it.
/// </summary>
internal readonly record struct AnonymousGroupInfo(
    SequenceIR Sequence,
    GroupModifier Modifier,
    int GroupIndex,
    IReadOnlyList<FieldLabelIR> Labels);

internal static partial class CapturePlan
{
    /// <summary>
    /// Detects anonymous groups in a rule alternative by walking its expression tree
    /// left-to-right. An anonymous group is a <see cref="SequenceIR"/> nested directly
    /// inside a <see cref="ZeroOrMoreIR"/>, <see cref="OneOrMoreIR"/>, or
    /// <see cref="OptionalIR"/> that holds two or more value-bearing elements
    /// (see <see cref="CountValueBearingElements"/>). A value-bearing element is a
    /// labelled element or an unlabelled rule reference; bare fixed tokens are
    /// structural and are consumed by the parser rather than stored, so they do not
    /// count. A group with zero or one value-bearing element is not projected as a
    /// struct -- it keeps the existing scalar/list/optional promotion. Each detected
    /// group is assigned a distinct <see cref="AnonymousGroupInfo.GroupIndex"/> in
    /// source order, starting from zero.
    /// </summary>
    internal static List<AnonymousGroupInfo> DetectAnonymousGroups(RuleAlternativeIR alt)
    {
        var groups = new List<AnonymousGroupInfo>();
        var index = 0;
        WalkForGroups(alt.Expression, alt.FieldLabels, groups, ref index);
        return groups;
    }

    /// <summary>
    /// Recursively walks an expression tree, recording anonymous groups. When a
    /// repetition or optional wraps a sequence with two or more value-bearing
    /// elements, that sequence is recorded as a group and the walk does not descend
    /// into it -- nested groups are resolved separately during struct emission.
    /// Repetitions/optionals with fewer than two value-bearing elements are left for
    /// the existing scalar/list/optional promotion. Bare sequences are traversed
    /// element by element so groups nested deeper in the alternative are still found.
    /// </summary>
    private static void WalkForGroups(
        ExpressionIR expr,
        IReadOnlyList<FieldLabelIR> labels,
        List<AnonymousGroupInfo> groups,
        ref int index)
    {
        switch(expr)
        {
            case ZeroOrMoreIR { Inner: SequenceIR zeroOrMoreSeq } when CountValueBearingElements(zeroOrMoreSeq, labels) >= 2:
                groups.Add(new AnonymousGroupInfo(zeroOrMoreSeq, GroupModifier.ZeroOrMore, index++, GetLabelsInside(zeroOrMoreSeq, labels)));
                break;

            case OneOrMoreIR { Inner: SequenceIR oneOrMoreSeq } when CountValueBearingElements(oneOrMoreSeq, labels) >= 2:
                groups.Add(new AnonymousGroupInfo(oneOrMoreSeq, GroupModifier.OneOrMore, index++, GetLabelsInside(oneOrMoreSeq, labels)));
                break;

            case OptionalIR { Inner: SequenceIR optionalSeq } when CountValueBearingElements(optionalSeq, labels) >= 2:
                groups.Add(new AnonymousGroupInfo(optionalSeq, GroupModifier.Optional, index++, GetLabelsInside(optionalSeq, labels)));
                break;

            case SequenceIR seq:
                foreach(var element in seq.Elements)
                {
                    WalkForGroups(element, labels, groups, ref index);
                }

                break;
        }
    }

    /// <summary>
    /// Returns true when at least one of the alternative's field labels references an
    /// expression reachable within the given sequence.
    /// </summary>
    private static bool HasLabelsInside(SequenceIR seq, IReadOnlyList<FieldLabelIR> labels)
    {
        var reachable = new HashSet<ExpressionIR>();
        CollectReachableExpressions(seq, reachable);
        return labels.Any(label => reachable.Contains(label.Expression));
    }

    /// <summary>
    /// Returns the subset of the alternative's field labels whose expressions are
    /// reachable within the given sequence, preserving the labels' source order.
    /// </summary>
    private static IReadOnlyList<FieldLabelIR> GetLabelsInside(SequenceIR seq, IReadOnlyList<FieldLabelIR> labels)
    {
        var reachable = new HashSet<ExpressionIR>();
        CollectReachableExpressions(seq, reachable);
        return labels.Where(label => reachable.Contains(label.Expression)).ToList();
    }

    /// <summary>
    /// Counts the value-bearing elements among the direct elements of a group's inner
    /// sequence (see <see cref="IsValueBearingElement"/>). A group projects a struct
    /// only when this count is two or more: a struct is needed exactly when there are
    /// two or more correlated values to store per occurrence. With one value-bearing
    /// element the existing single promotion (scalar/list/optional) suffices; with
    /// zero (only bare structural tokens) the existing lone-token promotion applies.
    /// </summary>
    private static int CountValueBearingElements(SequenceIR seq, IReadOnlyList<FieldLabelIR> labels)
    {
        var count = 0;
        foreach(var element in seq.Elements)
        {
            if(IsValueBearingElement(element, labels))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Returns true when a direct element of a group's inner sequence carries a value
    /// that must be stored: a labelled element (a <see cref="FieldLabelIR"/> references
    /// it), an unlabelled <see cref="RuleRefIR"/>, or a nested repetition/optional that
    /// wraps a labelled sequence (itself a nested group). Bare fixed tokens (unlabelled
    /// <see cref="TokenRefIR"/> such as <c>COMMA</c>, <c>DOT</c>, <c>EQ</c>) and
    /// unlabelled alternations are structural -- matched by the parser but not stored --
    /// so they are not value-bearing.
    /// </summary>
    private static bool IsValueBearingElement(ExpressionIR element, IReadOnlyList<FieldLabelIR> labels)
    {
        if(FindLabel(element, labels) != null)
        {
            return true;
        }

        if(element is RuleRefIR)
        {
            return true;
        }

        return element switch
        {
            ZeroOrMoreIR { Inner: SequenceIR nestedSeq } => HasLabelsInside(nestedSeq, labels),
            OneOrMoreIR { Inner: SequenceIR nestedSeq } => HasLabelsInside(nestedSeq, labels),
            OptionalIR { Inner: SequenceIR nestedSeq } => HasLabelsInside(nestedSeq, labels),
            _ => false,
        };
    }

    /// <summary>
    /// Adds the given expression and every descendant reachable through sequences,
    /// alternations, optionals, and repetitions to <paramref name="result"/>.
    /// Membership uses reference identity, matching how field labels reference the
    /// expression-node instances that live in the tree.
    /// </summary>
    private static void CollectReachableExpressions(ExpressionIR expr, HashSet<ExpressionIR> result)
    {
        if(!result.Add(expr))
        {
            return;
        }

        switch(expr)
        {
            case SequenceIR seq:
                foreach(var element in seq.Elements)
                {
                    CollectReachableExpressions(element, result);
                }

                break;

            case AlternationIR alternation:
                foreach(var alternative in alternation.Alternatives)
                {
                    CollectReachableExpressions(alternative, result);
                }

                break;

            case OptionalIR optional:
                CollectReachableExpressions(optional.Inner, result);
                break;

            case ZeroOrMoreIR zeroOrMore:
                CollectReachableExpressions(zeroOrMore.Inner, result);
                break;

            case OneOrMoreIR oneOrMore:
                CollectReachableExpressions(oneOrMore.Inner, result);
                break;
        }
    }

    // Build fields once using relative group names. Only after sharing is settled
    // do we know the enclosing struct name for nested declarations.
    private static List<Capture> GroupFields(SequenceIR sequence, IReadOnlyList<FieldLabelIR> labels)
    {
        var fields = new List<Capture>();
        var used = new HashSet<string>();
        var index = 0;
        foreach(var element in sequence.Elements)
        {
            if(TryGetNestedGroup(element, labels) is { } nested)
            {
                var group = new CaptureGroup("Group" + index, index, GroupFields(nested.Sequence, labels));
                fields.Add(GroupMember(EnsureUnique(group.StructName, used), group, nested.Sequence, nested.Modifier));
                index++;
                continue;
            }

            var label = FindLabel(element, labels);
            var name = label?.Label ?? (element as RuleRefIR)?.Rule.Name;
            if(name != null)
            {
                var source = Representative(element, []);
                fields.Add(new Capture(EnsureUnique(PascalCase(name), used), CaptureType.For(source, Modifier(element)),
                    source, label?.Label));
            }
        }

        return fields;
    }

    private static CaptureGroup NameGroup(string name, int index, IReadOnlyList<Capture> fields)
    {
        return new CaptureGroup(name, index, fields.Select(field =>
        {
            if(field.Group is not { } nested)
            {
                return field;
            }

            var child = NameGroup(name + nested.StructName, nested.Index, nested.Fields);
            return field with { Group = child, Type = field.Type with { Symbol = child.StructName } };
        }).ToList());
    }

    private static Capture GroupMember(string name, CaptureGroup group, SequenceIR source, GroupModifier modifier)
    {
        var cardinality = modifier switch
        {
            GroupModifier.Optional => Cardinality.Optional,
            GroupModifier.OneOrMore => Cardinality.OneOrMore,
            GroupModifier.ZeroOrMore => Cardinality.ZeroOrMore,
            _ => Cardinality.One,
        };
        return new Capture(name, new CaptureType(CaptureKind.Group, group.StructName, cardinality), source, Group: group);
    }

    internal static (SequenceIR Sequence, GroupModifier Modifier)? TryGetNestedGroup(
        ExpressionIR element,
        IReadOnlyList<FieldLabelIR> groupLabels)
    {
        return element switch
        {
            ZeroOrMoreIR { Inner: SequenceIR zeroOrMoreSeq } when HasLabelsInside(zeroOrMoreSeq, groupLabels)
                => (zeroOrMoreSeq, GroupModifier.ZeroOrMore),
            OneOrMoreIR { Inner: SequenceIR oneOrMoreSeq } when HasLabelsInside(oneOrMoreSeq, groupLabels)
                => (oneOrMoreSeq, GroupModifier.OneOrMore),
            OptionalIR { Inner: SequenceIR optionalSeq } when HasLabelsInside(optionalSeq, groupLabels)
                => (optionalSeq, GroupModifier.Optional),
            _ => null,
        };
    }

    private static FieldLabelIR? FindLabel(ExpressionIR element, IReadOnlyList<FieldLabelIR> labels)
    {
        foreach(var label in labels)
        {
            if(ReferenceEquals(label.Expression, element))
            {
                return label;
            }
        }

        return null;
    }

}
