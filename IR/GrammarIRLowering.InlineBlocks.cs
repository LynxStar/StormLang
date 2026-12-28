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
        ExpressionIR LowerElement(StormExpression element, StormRuleDecl owner, List<FieldLabelIR> labels)
        {
            return LowerRuleExpression(element, owner, tokensByName, rulesByName, literals, blocks, labels, diagnostics);
        }

        InlineBlockIR LowerBlock(ResolvedBlock block)
        {
            var prefixLabels = new List<FieldLabelIR>();
            var body = LowerElement(block.Prefix.Body, block.Prefix, prefixLabels);
            var prefix = body is SequenceIR sequence ? sequence.Elements : [body];
            var arms = new List<InlineArmIR>();
            var bindings = new Dictionary<InlineArmIR, PrefixBinding>();
            foreach(var arm in block.Arms)
            {
                var labels = new List<FieldLabelIR>();
                ExpressionIR tail = arm.Nested != null
                    ? LowerBlock(arm.Nested)
                    : arm.Tail.Count == 1
                        ? LowerElement(arm.Tail[0], arm.Target, labels)
                        : LowerElement(new StormSequenceExpr(arm.Tail), arm.Target, labels);
                var lowered = new InlineArmIR(arm.Syntax.AlternativeName, arm.Syntax.Label, rulesByName[arm.Target.Name], tail, labels);
                arms.Add(lowered);
                bindings.Add(lowered, arm.Binding);
            }

            return new InlineBlockIR(rulesByName[block.Prefix.Name], prefix, prefixLabels, arms, bindings);
        }

        return LowerBlock(blocks.Find(syntax)!);
    }
}
