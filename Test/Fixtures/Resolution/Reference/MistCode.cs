using System.Text;
using Storm.SourceGenerator.Frontend;

internal sealed class MistCode
{
    public StringBuilder Code { get; } = new();
    private readonly Dictionary<object, string> emitted = new(ReferenceEqualityComparer.Instance);
    private int next;

    internal static string Q(string? value)
    {
        return value is null ? "void" : "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t").Replace("\0", "\\0") + "\"";
    }

    public string Value(object value)
    {
        if(emitted.TryGetValue(value, out var known)) { return known; }
        var constructor = value switch
        {
            StormFile file => $"new StormFile({(file.GrammarDeclaration is { } grammar ? Value(grammar) : "void")}, {List("StormImport", file.Imports.Select(Value))}, {List("StormDeclaration", file.Declarations.Select(Value))})",
            StormGrammarDecl grammar => $"new StormGrammarDecl({Q(grammar.Name)}, {grammar.Offset}, {grammar.Line}, {grammar.Column})",
            StormImport import => $"new StormImport({Q(import.Path)}, {Q(import.Alias)}, {import.Offset}, {import.Line}, {import.Column})",
            StormModeDecl mode => $"new StormModeDecl({Q(mode.Name)}, {List("StormDeclaration", mode.Declarations.Select(Value))}, {Position(mode)})",
            StormTraitDecl trait => $"new StormTraitDecl({Q(trait.Name)}, {List("StormTraitField", trait.Fields.Select(Value))}, {Strings(trait.ComposedTraits)}, {Position(trait)})",
            StormRuleDecl rule => $"new StormRuleDecl({Q(rule.Name)}, {Value(rule.Body)}, {Position(rule)}, {rule.IsMemo.ToString().ToLowerInvariant()}, {Strings(rule.TraitBindings)})",
            StormTokenDecl token => $"new StormTokenDecl({Q(token.Name)}, {Value(token.Body)}, {Position(token)}, {Action(token.Action)})",
            StormHiddenTokenDecl hidden => $"new StormHiddenTokenDecl({Q(hidden.Name)}, {Value(hidden.Body)}, {Position(hidden)}, {Action(hidden.Action)})",
            StormFragmentDecl fragment => $"new StormFragmentDecl({Q(fragment.Name)}, {Value(fragment.Body)}, {Position(fragment)})",
            StormTraitField field => $"new StormTraitField({Q(field.FieldName)}, {Q(field.TypeName)}, StormFieldCardinality.{field.Cardinality})",
            StormSequenceExpr sequence => $"new StormSequenceExpr({List("StormExpression", sequence.Elements.Select(Value))})",
            StormAlternationExpr alternation => $"new StormAlternationExpr({List("StormExpression", alternation.Alternatives.Select(Value))})",
            StormOptionalExpr optional => $"new StormOptionalExpr({Value(optional.Inner)})",
            StormZeroOrMoreExpr zero => $"new StormZeroOrMoreExpr({Value(zero.Inner)})",
            StormOneOrMoreExpr one => $"new StormOneOrMoreExpr({Value(one.Inner)})",
            StormGroupExpr group => $"new StormGroupExpr({Value(group.Inner)})",
            StormPredicateExpr predicate => $"new StormPredicateExpr({Value(predicate.Inner)}, {predicate.IsNegated.ToString().ToLowerInvariant()})",
            StormLabeledExpr labeled => $"new StormLabeledExpr({Q(labeled.Label)}, {Value(labeled.Element)})",
            StormNamedAlternative named => $"new StormNamedAlternative({Value(named.Expression)}, {Q(named.AlternativeName)}, {Strings(named.TraitBindings)})",
            StormInlineBlockExpr block => $"new StormInlineBlockExpr({Value(block.Prefix)}, {List("StormInlineArm", block.Arms.Select(Value))}, {block.Offset}, {block.Line}, {block.Column})",
            StormInlineArm arm => $"new StormInlineArm({Value(arm.Expression)}, {Q(arm.AlternativeName)}, {Q(arm.Label)})",
            StormReferenceExpr reference => $"new StormReferenceExpr({Q(reference.Name)})",
            StormQualifiedReferenceExpr qualified => $"new StormQualifiedReferenceExpr({Q(qualified.Qualifier)}, {Q(qualified.Name)})",
            StormStringLiteralExpr literal => $"new StormStringLiteralExpr({Q(literal.Value)})",
            StormCharClassExpr charClass => $"new StormCharClassExpr({Q(charClass.Text)})",
            StormRegexLiteralExpr regex => $"new StormRegexLiteralExpr({Q(regex.Pattern)})",
            _ => throw new InvalidOperationException(value.GetType().Name),
        };
        var name = "v" + next++;
        emitted[value] = name;
        Code.AppendLine($"        var {name} = {constructor};");
        return name;
    }

    private static string Position(StormDeclaration declaration) => $"{declaration.Offset}, {declaration.Line}, {declaration.Column}";
    private static string Action(StormModeAction? action) => action switch
    {
        StormPushAction push => $"new StormPushAction({Q(push.ModeName)})",
        StormPopAction => "new StormPopAction()",
        _ => "void",
    };

    public static string List(string type, IEnumerable<string> values) => $"new List<{type}> {{ {string.Join(", ", values)} }}";
    public static string Strings(IReadOnlyList<string>? values) => values is null ? "void" : List("string", values.Select(Q));
}
