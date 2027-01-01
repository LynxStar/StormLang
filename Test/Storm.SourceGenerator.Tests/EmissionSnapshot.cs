using System.Globalization;
using System.Text;
using Storm.SourceGenerator.Emit;
using Storm.SourceGenerator.IR;

namespace Storm.SourceGenerator.Tests;

/// <summary>
/// Writes an emission input as the definition list described in Test/Fixtures/Emit/README.md, which the Mist suite
/// reads back until lowering to the IR exists in Mist. Every expression keeps its identity.
/// </summary>
internal sealed class EmissionSnapshot
{
    private readonly StringBuilder lines = new();
    private readonly Dictionary<ExpressionIR, int> expressions = [];
    private readonly Dictionary<TokenIR, int> tokens = [];
    private readonly Dictionary<RuleIR, int> rules = [];
    private readonly Dictionary<TraitIR, int> traits = [];
    private readonly Queue<RuleIR> pending = new();

    public static string Write(EmissionContext context)
    {
        var snapshot = new EmissionSnapshot();
        snapshot.Grammar(context);
        return snapshot.lines.ToString();
    }

    private void Grammar(EmissionContext context)
    {
        Line("storm-ir", "1");
        Line("namespace", Text(context.ConsumerNamespace));
        Line("name", Text(context.GrammarName));
        Line(["modes", .. context.Grammar.Modes.Select(Text)]);
        var tokenIds = context.Grammar.Tokens.Select(Token).ToList();
        var ruleIds = context.Grammar.Rules.Select(Rule).ToList();
        while(pending.Count > 0)
        {
            Alternatives(pending.Dequeue());
        }

        Line(["tokens", .. tokenIds]);
        Line(["rules", .. ruleIds]);
        Line(["memo", .. context.Memoization.MemoizedRuleNames.Select(Text)]);
        Line(["traits", .. context.Traits.Select(Trait).ToList()]);
        foreach(var binding in context.RuleTraitBindings)
        {
            var bound = binding.Value.Select(Trait).ToList();
            Line(["bind", Text(binding.Key), .. bound]);
        }
    }

    private string Token(TokenIR token)
    {
        if(!tokens.TryGetValue(token, out var id))
        {
            var pattern = Expression(token.Expression);
            var action = token.ModeAction switch
            {
                PushModeIR push => "push" + Text(push.ModeName),
                PopModeIR => "pop",
                _ => "none",
            };
            id = tokens.Count;
            tokens[token] = id;
            Line("t", Text(token.Name), pattern, Flag(token.IsHidden), Number(token.DeclarationIndex), Flag(token.IsSynthetic), Text(token.Mode), action, Text(token.DisplayName), Text(token.DeclarationFile));
        }

        return Number(id);
    }

    private string Rule(RuleIR rule)
    {
        if(!rules.TryGetValue(rule, out var id))
        {
            id = rules.Count;
            rules[rule] = id;
            pending.Enqueue(rule);
            Line("r", Text(rule.Name), Flag(rule.IsMemo), Text(rule.DisplayName));
        }

        return Number(id);
    }

    private void Alternatives(RuleIR rule)
    {
        foreach(var alternative in rule.Alternatives)
        {
            var expression = Expression(alternative.Expression);
            Line(["a", Number(rules[rule]), Text(alternative.AlternativeName), expression, .. Labels(alternative.FieldLabels)]);
        }
    }

    private string Trait(TraitIR trait)
    {
        if(!traits.TryGetValue(trait, out var id))
        {
            var composed = trait.ComposedTraits.Select(Trait).ToList();
            id = traits.Count;
            traits[trait] = id;
            Line(["i", Text(trait.Name), Number(composed.Count), .. composed, .. trait.Fields.SelectMany(Field)]);
        }

        return Number(id);
    }

    private static string[] Field(TraitFieldIR field)
    {
        return [Text(field.FieldName), Text(field.TypeName), Flag(field.IsToken), Number((int)field.Cardinality)];
    }

    private List<string> Labels(IReadOnlyList<FieldLabelIR> labels)
    {
        return [Number(labels.Count), .. labels.SelectMany(label => new[] { Text(label.Label), Expression(label.Expression) })];
    }

    private static ExpressionIR Pattern(TokenTestIR test)
    {
        return test switch
        {
            TokenMatchIR match => new TokenRefIR(match.Token, match.Text),
            TokenChoiceTestIR choice => new AlternationIR([.. choice.Tests.Select(Pattern)]),
            TokenSequenceTestIR sequence => new SequenceIR([.. sequence.Tests.Select(Pattern)]),
            _ => throw new InvalidOperationException(test.GetType().Name),
        };
    }

    private string Expression(ExpressionIR expression)
    {
        if(!expressions.TryGetValue(expression, out var id))
        {
            var definition = expression switch
            {
                SequenceIR sequence => ["seq", .. sequence.Elements.Select(Expression)],
                AlternationIR alternation => ["alt", .. alternation.Alternatives.Select(Expression)],
                OptionalIR optional => ["opt", Expression(optional.Inner)],
                ZeroOrMoreIR zeroOrMore => ["zom", Expression(zeroOrMore.Inner)],
                OneOrMoreIR oneOrMore => ["oom", Expression(oneOrMore.Inner)],
                RulePredicateIR rule => ["pred", Flag(rule.IsNegated), Expression(new RuleRefIR(rule.Rule))],
                TokenPredicateIR token => ["pred", Flag(token.IsNegated), Expression(Pattern(token.Test))],
                StringLiteralIR literal => ["lit", Text(literal.Value)],
                CharClassIR charClass => ["cls", Text(charClass.Text)],
                RegexLiteralIR regex => ["regex", Text(regex.Pattern)],
                TokenRefIR reference => ["tok", Token(reference.Token), Text(reference.Text)],
                RuleRefIR reference => ["ref", Rule(reference.Rule)],
                InlineFragmentIR fragment => ["frag", Text(fragment.FragmentName), Expression(fragment.Body)],
                InlineBlockIR block => InlineBlock(block),
                _ => throw new InvalidOperationException(expression.GetType().Name),
            };
            id = expressions.Count;
            expressions[expression] = id;
            Line(["x", .. definition]);
        }

        return Number(id);
    }

    private string[] InlineBlock(InlineBlockIR block)
    {
        var fields = new List<string> { "inline", Rule(block.PrefixRule), Number(block.PrefixElements.Count) };
        fields.AddRange(block.PrefixElements.Select(Expression));
        fields.AddRange(Labels(block.PrefixLabels));
        fields.Add(Number(block.Arms.Count));
        foreach(var arm in block.Arms)
        {
            fields.AddRange([Text(arm.AlternativeName), Text(arm.Label), Rule(arm.TargetRule), Expression(arm.TailExpression)]);
            fields.AddRange(Labels(arm.TailLabels));
        }

        return [.. fields];
    }

    private void Line(params string[] fields)
    {
        _ = lines.Append(string.Join(" ", fields)).Append('\n');
    }

    private static string Flag(bool value)
    {
        return value ? "1" : "0";
    }

    private static string Number(int value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    internal static string Text(string? value)
    {
        return value == null ? "-" : "=" + string.Concat(value.Select(c => c is > ' ' and < '\u007f' and not '\\'
            ? c.ToString()
            : "\\" + ((int)c).ToString("x4", CultureInfo.InvariantCulture)));
    }
}