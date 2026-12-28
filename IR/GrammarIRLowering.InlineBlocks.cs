using System.Collections.Generic;
using Storm.SourceGenerator.Diagnostics;
using Storm.SourceGenerator.Frontend;

namespace Storm.SourceGenerator.IR;

public static partial class GrammarIRLowering
{
    // ---------------------------------------------------------------
    //  Inline block lowering
    // ---------------------------------------------------------------

    /// <summary>
    /// Lowers a <see cref="StormInlineBlockExpr"/> into an <see cref="InlineBlockIR"/>.
    /// Resolves the prefix rule, extracts its body elements and labels,
    /// then for each arm strips the prefix reference from the arm rule's body
    /// and lowers the remaining tail elements.
    /// </summary>
    private static ExpressionIR LowerInlineBlock(
        StormInlineBlockExpr inlineBlock,
        Dictionary<string, TokenIR> tokensByName,
        Dictionary<string, RuleIR> rulesByName,
        LiteralTokens literals,
        Dictionary<string, StormDeclaration> ruleDeclarations,
        List<StormDiagnostic> diagnostics)
    {
        // 1. Resolve the prefix rule and lower its body elements
        var prefixRuleName = ((StormReferenceExpr)inlineBlock.Prefix).Name;
        if(!ruleDeclarations.TryGetValue(prefixRuleName, out var prefixDecl))
        {
            diagnostics.Add(UnresolvedInlineRule(inlineBlock, "prefix", prefixRuleName));
            return new StringLiteralIR("");
        }

        var prefixLabels = new List<FieldLabelIR>();
        var prefixElements = LowerPrefixBody(prefixDecl, tokensByName, rulesByName, literals, ruleDeclarations, prefixLabels, diagnostics);

        // 2. Lower each arm
        var arms = new List<InlineArmIR>();
        foreach(var arm in inlineBlock.Arms)
        {
            // Handle nested inline blocks recursively
            if(arm.Expression is StormInlineBlockExpr nestedBlock)
            {
                if(LowerInlineBlock(nestedBlock, tokensByName, rulesByName, literals, ruleDeclarations, diagnostics) is InlineBlockIR nestedIR)
                {
                    arms.Add(new InlineArmIR(arm.AlternativeName, arm.Label, nestedIR.PrefixRule, nestedIR, []));
                }

                continue;
            }

            // The arm's Expression is a StormReferenceExpr naming the target rule
            var armRuleName = ((StormReferenceExpr)arm.Expression).Name;
            if(!ruleDeclarations.TryGetValue(armRuleName, out var armDecl))
            {
                diagnostics.Add(UnresolvedInlineRule(inlineBlock, "arm", armRuleName));
                continue;
            }

            var armRuleIR = rulesByName[armRuleName];

            // Get the arm rule's body sequence elements
            var tailLabels = new List<FieldLabelIR>();
            var tailExpression = LowerArmTail(armDecl, prefixRuleName, prefixElements.Count, tokensByName, rulesByName, literals, ruleDeclarations, tailLabels, diagnostics);

            var armIR = new InlineArmIR(
                arm.AlternativeName,
                arm.Label,
                armRuleIR,
                tailExpression,
                tailLabels);
            arms.Add(armIR);
        }

        return new InlineBlockIR(rulesByName[prefixRuleName], prefixElements, prefixLabels, arms);
    }

    private static StormDiagnostic UnresolvedInlineRule(StormInlineBlockExpr inlineBlock, string role, string ruleName)
    {
        return new StormDiagnostic(
            StormDiagnosticIds.STORM_UNDEFINED_REFERENCE,
            StormDiagnosticSeverity.Error,
            $"Cannot resolve inline block {role} '{ruleName}' to a rule in IR lowering",
            null,
            inlineBlock.Line,
            inlineBlock.Column);
    }

    /// <summary>
    /// Lowers the prefix rule's body into a list of IR elements.
    /// The prefix rule always has a single-sequence body (verified by InlinePrefixVerification).
    /// </summary>
    private static IReadOnlyList<ExpressionIR> LowerPrefixBody(
        StormDeclaration rule,
        Dictionary<string, TokenIR> tokensByName,
        Dictionary<string, RuleIR> rulesByName,
        LiteralTokens literals,
        Dictionary<string, StormDeclaration> ruleDeclarations,
        List<FieldLabelIR> prefixLabels,
        List<StormDiagnostic> diagnostics)
    {
        var elements = new List<ExpressionIR>();

        if(rule.Body is StormSequenceExpr seq)
        {
            foreach(var element in seq.Elements)
            {
                elements.Add(LowerRuleExpression(element, rule, tokensByName, rulesByName, literals, ruleDeclarations, prefixLabels, diagnostics));
            }
        }
        else
        {
            // Single-element body (not wrapped in a sequence)
            elements.Add(LowerRuleExpression(rule.Body, rule, tokensByName, rulesByName, literals, ruleDeclarations, prefixLabels, diagnostics));
        }

        return elements;
    }

    /// <summary>
    /// Lowers an arm rule's body after stripping the leading prefix elements.
    /// If the arm rule starts with a reference to the prefix rule (possibly labeled),
    /// strip just that one element. Otherwise, strip elements by prefix count
    /// (for arm rules that have the prefix elements inline).
    /// </summary>
    private static ExpressionIR LowerArmTail(
        StormDeclaration rule,
        string prefixRuleName,
        int prefixElementCount,
        Dictionary<string, TokenIR> tokensByName,
        Dictionary<string, RuleIR> rulesByName,
        LiteralTokens literals,
        Dictionary<string, StormDeclaration> ruleDeclarations,
        List<FieldLabelIR> tailLabels,
        List<StormDiagnostic> diagnostics)
    {
        // Determine how many leading elements to strip
        var stripCount = ComputeStripCount(rule.Body, prefixRuleName, prefixElementCount);

        if(rule.Body is StormSequenceExpr seq)
        {
            if(seq.Elements.Count <= stripCount)
            {
                // Only the prefix elements — empty tail
                return new SequenceIR(new List<ExpressionIR>());
            }

            var tailElements = new List<ExpressionIR>();
            for(var i = stripCount; i < seq.Elements.Count; i++)
            {
                tailElements.Add(LowerRuleExpression(seq.Elements[i], rule, tokensByName, rulesByName, literals, ruleDeclarations, tailLabels, diagnostics));
            }

            if(tailElements.Count == 1)
            {
                return tailElements[0];
            }

            return new SequenceIR(tailElements);
        }
        else
        {
            // Single-element body — if strip count >= 1, it's all prefix
            if(stripCount >= 1)
            {
                return new SequenceIR(new List<ExpressionIR>());
            }

            return LowerRuleExpression(rule.Body, rule, tokensByName, rulesByName, literals, ruleDeclarations, tailLabels, diagnostics);
        }
    }

    /// <summary>
    /// Determines how many leading elements to strip from the arm rule's body.
    /// If the first element is a reference to the prefix rule (possibly labeled),
    /// strip just 1 element. Otherwise, strip by prefix element count (inline prefix).
    /// </summary>
    private static int ComputeStripCount(StormExpression body, string prefixRuleName, int prefixElementCount)
    {
        StormExpression? firstElement = null;

        if(body is StormSequenceExpr seq)
        {
            if(seq.Elements.Count > 0)
            {
                firstElement = seq.Elements[0];
            }
        }
        else
        {
            firstElement = body;
        }

        if(firstElement == null)
        {
            return prefixElementCount;
        }

        // Unwrap label if present
        if(firstElement is StormLabeledExpr labeled)
        {
            firstElement = labeled.Element;
        }

        // Check if the first element is a reference to the prefix rule
        if(firstElement is StormReferenceExpr refExpr && refExpr.Name == prefixRuleName)
        {
            return 1; // Strip just the rule reference
        }

        // Otherwise, the prefix elements are inline — strip by count
        return prefixElementCount;
    }
}
