using System.Collections.Generic;
using Storm.SourceGenerator.Diagnostics;
using Storm.SourceGenerator.Frontend;
using Storm.SourceGenerator.Resolve;

namespace Storm.SourceGenerator.IR;

public static partial class GrammarIRLowering
{
    private static InlineBlockIR LowerInlineBlock(
        StormInlineBlockExpr syntax,
        Dictionary<string, TokenIR> tokensByName,
        Dictionary<string, RuleIR> rulesByName,
        LiteralTokens literals,
        InlineBlocks blocks,
        List<StormDiagnostic> diagnostics)
    {
        ExpressionIR lowerElement(StormExpression element, StormRuleDecl owner, List<FieldLabelIR> labels)
        {
            return LowerRuleExpression(element, owner, tokensByName, rulesByName, literals, blocks, labels, diagnostics);
        }

        InlineBlockIR lowerBlock(ResolvedBlock block)
        {
            var prefixLabels = new List<FieldLabelIR>();
            var body = lowerElement(block.Prefix.Body, block.Prefix, prefixLabels);
            var prefix = body is SequenceIR sequence ? sequence.Elements : [body];
            var arms = new List<InlineArmIR>();
            var bindings = new Dictionary<InlineArmIR, PrefixBinding>();
            foreach(var arm in block.Arms)
            {
                var labels = new List<FieldLabelIR>();
                var tail = arm.Nested != null
                    ? lowerBlock(arm.Nested)
                    : arm.Tail.Count == 1
                        ? lowerElement(arm.Tail[0], arm.Target, labels)
                        : lowerElement(new StormSequenceExpr(arm.Tail), arm.Target, labels);
                var lowered = new InlineArmIR(arm.Syntax.AlternativeName, arm.Syntax.Label, rulesByName[arm.Target.Name], tail, labels);
                arms.Add(lowered);
                bindings.Add(lowered, arm.Binding);
            }

            return new InlineBlockIR(rulesByName[block.Prefix.Name], prefix, prefixLabels, arms, bindings);
        }

        return lowerBlock(blocks.Find(syntax)!);
    }
}