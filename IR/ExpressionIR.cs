using System.Collections.Generic;
using System.Linq;
using Storm.SourceGenerator.Resolve;

namespace Storm.SourceGenerator.IR;

/// <summary>
/// Base type for all lowered grammar expression nodes.
/// </summary>
public abstract class ExpressionIR
{
}

/// <summary>
/// A sequence of two or more sub-expressions.
/// </summary>
public sealed class SequenceIR : ExpressionIR
{
    public IReadOnlyList<ExpressionIR> Elements { get; }

    public SequenceIR(IReadOnlyList<ExpressionIR> elements)
    {
        Elements = elements;
    }
}

/// <summary>
/// An alternation of two or more sub-expressions.
/// </summary>
public sealed class AlternationIR : ExpressionIR
{
    public IReadOnlyList<ExpressionIR> Alternatives { get; }

    public bool IsTokenChoice => Alternatives.All(alternative => alternative is TokenRefIR or StringLiteralIR);

    public AlternationIR(IReadOnlyList<ExpressionIR> alternatives)
    {
        Alternatives = alternatives;
    }
}

/// <summary>
/// An optional expression: <c>E?</c>
/// </summary>
public sealed class OptionalIR : ExpressionIR
{
    public ExpressionIR Inner { get; }

    public OptionalIR(ExpressionIR inner)
    {
        Inner = inner;
    }
}

/// <summary>
/// A zero-or-more repetition: <c>E*</c>
/// </summary>
public sealed class ZeroOrMoreIR : ExpressionIR
{
    public ExpressionIR Inner { get; }

    public ZeroOrMoreIR(ExpressionIR inner)
    {
        Inner = inner;
    }
}

/// <summary>
/// A one-or-more repetition: <c>E+</c>
/// </summary>
public sealed class OneOrMoreIR : ExpressionIR
{
    public ExpressionIR Inner { get; }

    public OneOrMoreIR(ExpressionIR inner)
    {
        Inner = inner;
    }
}

/// <summary>
/// A string literal: <c>"fn"</c>
/// </summary>
public sealed class StringLiteralIR : ExpressionIR
{
    public string Value { get; }

    public StringLiteralIR(string value)
    {
        Value = value;
    }
}

/// <summary>
/// A character class: <c>[a-zA-Z_]</c>
/// </summary>
public sealed class CharClassIR : ExpressionIR
{
    public string Text { get; }

    public CharClassIR(string text)
    {
        Text = text;
    }
}

/// <summary>
/// A reference to a <see cref="TokenIR"/> in the lowered grammar.
/// </summary>
public sealed class TokenRefIR : ExpressionIR
{
    public TokenIR Token { get; }

    public string? Text { get; }

    public TokenRefIR(TokenIR token, string? text = null)
    {
        Token = token;
        Text = text;
    }
}

/// <summary>
/// A reference to a <see cref="RuleIR"/> in the lowered grammar.
/// </summary>
public sealed class RuleRefIR : ExpressionIR
{
    public RuleIR Rule { get; }

    public RuleRefIR(RuleIR rule)
    {
        Rule = rule;
    }
}

/// <summary>
/// A fragment expression that has been inlined into a token expression.
/// Wraps the fragment's body expression after inlining.
/// </summary>
public sealed class InlineFragmentIR : ExpressionIR
{
    /// <summary>
    /// The name of the original fragment that was inlined.
    /// </summary>
    public string FragmentName { get; }

    /// <summary>
    /// The inlined body expression of the fragment.
    /// </summary>
    public ExpressionIR Body { get; }

    public InlineFragmentIR(string fragmentName, ExpressionIR body)
    {
        FragmentName = fragmentName;
        Body = body;
    }
}

/// <summary>
/// A regex literal pattern: <c>`[a-zA-Z]+`</c>
/// </summary>
public sealed class RegexLiteralIR : ExpressionIR
{
    public string Pattern { get; }

    public RegexLiteralIR(string pattern)
    {
        Pattern = pattern;
    }
}

/// <summary>
/// An inline block in the lowered IR. Contains the prefix expression
/// sequence and the list of arms with their tails.
/// </summary>
public sealed class InlineBlockIR : ExpressionIR
{
    public RuleIR PrefixRule { get; }
    public IReadOnlyList<ExpressionIR> PrefixElements { get; }
    public IReadOnlyList<FieldLabelIR> PrefixLabels { get; }
    public IReadOnlyList<InlineArmIR> Arms { get; }

    internal IReadOnlyDictionary<InlineArmIR, PrefixBinding> Bindings { get; }

    // Direct IR callers supply pre-split tails without a resolved grammar.
    public InlineBlockIR(
        RuleIR prefixRule,
        IReadOnlyList<ExpressionIR> prefixElements,
        IReadOnlyList<FieldLabelIR> prefixLabels,
        IReadOnlyList<InlineArmIR> arms)
        : this(prefixRule, prefixElements, prefixLabels, arms, arms.ToDictionary(arm => arm, arm =>
        {
            var body = arm.TargetRule.Alternatives[0].Expression;
            var first = body is SequenceIR sequence ? sequence.Elements.FirstOrDefault() : body;
            return PrefixBinding.For(prefixRule.Name, prefixElements.Count, (first as RuleRefIR)?.Rule.Name);
        }))
    {
    }

    internal InlineBlockIR(
        RuleIR prefixRule,
        IReadOnlyList<ExpressionIR> prefixElements,
        IReadOnlyList<FieldLabelIR> prefixLabels,
        IReadOnlyList<InlineArmIR> arms,
        IReadOnlyDictionary<InlineArmIR, PrefixBinding> bindings)
    {
        Bindings = bindings;
        PrefixRule = prefixRule;
        PrefixElements = prefixElements;
        PrefixLabels = prefixLabels;
        Arms = arms;
    }

    public IEnumerable<InlineArmIR> LeafArms()
    {
        return Arms.SelectMany(arm => arm.TailExpression is InlineBlockIR nested ? nested.LeafArms() : [arm]);
    }
}

/// <summary>
/// A single arm within an <see cref="InlineBlockIR"/>, containing the tail expression
/// (the arm's rule body with the prefix stripped).
/// </summary>
public sealed class InlineArmIR
{
    public string AlternativeName { get; }
    public string? Label { get; }
    public RuleIR TargetRule { get; }
    public ExpressionIR TailExpression { get; }
    public IReadOnlyList<FieldLabelIR> TailLabels { get; }

    public InlineArmIR(
        string alternativeName,
        string? label,
        RuleIR targetRule,
        ExpressionIR tailExpression,
        IReadOnlyList<FieldLabelIR> tailLabels)
    {
        AlternativeName = alternativeName;
        Label = label;
        TargetRule = targetRule;
        TailExpression = tailExpression;
        TailLabels = tailLabels;
    }
}
