using System.Collections.Generic;
using Storm.SourceGenerator.Diagnostics;
using Storm.SourceGenerator.Emit;
using Storm.SourceGenerator.Frontend;

namespace Storm.SourceGenerator.IR;

public static partial class GrammarIRLowering
{
    private static ExpressionIR LowerPredicate(ExpressionIR operand, bool isNegated, StormDeclaration rule, List<StormDiagnostic> diagnostics)
    {
        if(operand is RuleRefIR ruleRef)
        {
            return new RulePredicateIR(ruleRef.Rule, isNegated);
        }

        var offset = 0;
        var hidden = new HashSet<TokenIR>();
        var test = LowerTokenTest(operand, ref offset, hidden);
        foreach(var token in hidden)
        {
            diagnostics.Add(new StormDiagnostic(
                StormDiagnosticIds.STORM_UNSUPPORTED_CONSTRUCT,
                StormDiagnosticSeverity.Error,
                UnemittableShapes.HiddenTokenMessage(rule.Name, token),
                null, rule.Line, rule.Column));
        }

        if(test == null)
        {
            diagnostics.Add(new StormDiagnostic(
                StormDiagnosticIds.STORM_UNSUPPORTED_CONSTRUCT,
                StormDiagnosticSeverity.Error,
                "A predicate body must be a rule reference or a fixed-width expression over tokens",
                null, 0, 0));
        }

        return test != null && hidden.Count == 0
            ? new TokenPredicateIR(test, isNegated)
            : new SequenceIR([]); // The diagnostic prevents emission.
    }

    private static TokenTestIR? LowerTokenTest(ExpressionIR operand, ref int offset, HashSet<TokenIR> hidden)
    {
        switch(operand)
        {
            case TokenRefIR reference:
                if(reference.Token.IsHidden)
                {
                    _ = hidden.Add(reference.Token);
                }

                return new TokenMatchIR(offset++, reference.Token, reference.Text);

            case SequenceIR { Elements.Count: > 0 } sequence:
                var elements = new List<TokenTestIR>();
                foreach(var element in sequence.Elements)
                {
                    if(LowerTokenTest(element, ref offset, hidden) is { } test)
                    {
                        elements.Add(test);
                    }
                }

                return elements.Count == sequence.Elements.Count ? new TokenSequenceTestIR(elements) : null;

            case AlternationIR alternation:
                var alternatives = new List<TokenTestIR>();
                int? end = null;
                foreach(var alternative in alternation.Alternatives)
                {
                    var next = offset;
                    if(LowerTokenTest(alternative, ref next, hidden) is { } test && (end == null || next == end))
                    {
                        end = next;
                        alternatives.Add(test);
                    }
                }

                if(end == null || alternatives.Count != alternation.Alternatives.Count)
                {
                    return null;
                }

                offset = end.Value;
                return new TokenChoiceTestIR(alternatives);

            default:
                return null;
        }
    }
}