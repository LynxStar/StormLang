using System;
using System.Collections.Generic;
using System.Linq;
using Storm.SourceGenerator.Diagnostics;
using Storm.SourceGenerator.Frontend;

namespace Storm.SourceGenerator.Resolve;

// A reference binds one target element to the whole prefix node. Otherwise the
// first Count elements correspond positionally, preserving the target's labels.
internal readonly record struct PrefixBinding(int Count, bool ByReference)
{
    internal static PrefixBinding For(string prefixName, int width, string? leadingRule)
    {
        return leadingRule == prefixName ? new PrefixBinding(1, true) : new PrefixBinding(width, false);
    }
}

internal sealed record ResolvedArm(StormInlineArm Syntax, StormRuleDecl Target, PrefixBinding Binding,
    IReadOnlyList<StormExpression> Tail, ResolvedBlock? Nested);

internal sealed record ResolvedBlock(StormInlineBlockExpr Syntax, StormRuleDecl Prefix,
    IReadOnlyList<StormExpression> Elements, IReadOnlyList<ResolvedArm> Arms);

/// <summary>Resolve once per effective grammar. The left-call graph uses the partial
/// results before the verification pass reports errors. Only valid plans reach lowering.</summary>
internal sealed class InlineBlocks
{
    private readonly Dictionary<StormInlineBlockExpr, ResolvedBlock> blocks = new();

    internal IReadOnlyList<StormDiagnostic> Diagnostics { get; }

    internal InlineBlocks(IEnumerable<StormDeclaration> declarations, Func<string, StormDeclaration?> lookup)
    {
        var diagnostics = new List<StormDiagnostic>();
        Diagnostics = diagnostics;
        foreach(var declaration in declarations)
        {
            Walk(declaration.Body);
        }

        void Walk(StormExpression expression)
        {
            if(expression is StormInlineBlockExpr block)
            {
                _ = Resolve(block);
                return;
            }

            IReadOnlyList<StormExpression> children = expression switch
            {
                StormSequenceExpr seq => seq.Elements,
                StormAlternationExpr alt => alt.Alternatives,
                StormOptionalExpr opt => [opt.Inner],
                StormZeroOrMoreExpr star => [star.Inner],
                StormOneOrMoreExpr plus => [plus.Inner],
                StormGroupExpr group => [group.Inner],
                StormPredicateExpr predicate => [predicate.Inner],
                StormLabeledExpr label => [label.Element],
                StormNamedAlternative named => [named.Expression],
                _ => [],
            };
            foreach(var child in children)
            {
                Walk(child);
            }
        }

        void Error(StormInlineBlockExpr block, string message, string? id = null)
        {
            diagnostics.Add(new StormDiagnostic(id ?? StormDiagnosticIds.STORM_INLINE_PREFIX_MISMATCH, StormDiagnosticSeverity.Error, message, null, block.Line, block.Column));
        }

        ResolvedBlock? Resolve(StormInlineBlockExpr block)
        {
            if(block.Prefix is not StormReferenceExpr reference)
            {
                Error(block, "Inline block prefix must be a rule reference. Anonymous inline prefixes are not supported.");
                return null;
            }

            if(lookup(reference.Name) is not StormRuleDecl prefix)
            {
                Error(block, $"Inline block prefix '{reference.Name}' does not resolve to a rule", StormDiagnosticIds.STORM_UNDEFINED_REFERENCE);
                return null;
            }

            if(prefix.Body is StormAlternationExpr)
            {
                Error(block, $"Prefix rule '{reference.Name}' has an alternation body; inline block prefix rules must have a single-sequence body");
                return null;
            }

            var elements = Elements(prefix.Body);
            var arms = new List<ResolvedArm>();
            foreach(var arm in block.Arms)
            {
                ResolvedBlock? nested = null;
                StormRuleDecl target;
                if(arm.Expression is StormInlineBlockExpr child)
                {
                    nested = Resolve(child);
                    if(nested == null)
                    {
                        continue;
                    }

                    target = nested.Prefix;
                }
                else if(arm.Expression is StormReferenceExpr name)
                {
                    if(lookup(name.Name) is not StormRuleDecl rule)
                    {
                        Error(block, $"Arm '{arm.AlternativeName}' in inline block references '{name.Name}', which does not resolve to a rule", StormDiagnosticIds.STORM_UNDEFINED_REFERENCE);
                        continue;
                    }

                    if(rule.Body is StormAlternationExpr)
                    {
                        Error(block, $"Arm '{arm.AlternativeName}' in inline block references rule '{name.Name}' which has an alternation body; arm rules must have a single-sequence body");
                        continue;
                    }

                    target = rule;
                }
                else
                {
                    Error(block, $"Arm '{arm.AlternativeName}' must reference a rule or an inline block.");
                    continue;
                }

                var body = nested?.Elements ?? Elements(target.Body);
                if(Match(reference.Name, elements, body) is not { } binding)
                {
                    if(nested == null)
                    {
                        Error(block, $"Arm '{arm.AlternativeName}' in inline block references rule '{target.Name}' which does not begin with prefix rule '{reference.Name}'.");
                        continue;
                    }

                    Error(nested.Syntax, $"Arm '{arm.AlternativeName}' is a nested inline block whose prefix rule '{target.Name}' does not begin with the enclosing prefix rule '{reference.Name}'.");
                    // The early graph can still walk the entire nested prefix conservatively.
                    binding = default;
                }

                arms.Add(new ResolvedArm(arm, target, binding, body.Skip(binding.Count).ToList(), nested));
            }

            return blocks[block] = new ResolvedBlock(block, prefix, elements, arms);
        }
    }

    internal ResolvedBlock? Find(StormInlineBlockExpr block)
    {
        return blocks.TryGetValue(block, out var resolved) ? resolved : null;
    }

    private static IReadOnlyList<StormExpression> Elements(StormExpression body)
    {
        return body is StormSequenceExpr sequence ? sequence.Elements : [body];
    }

    private static PrefixBinding? Match(string name, IReadOnlyList<StormExpression> prefix, IReadOnlyList<StormExpression> target)
    {
        var first = target.Count > 0 ? Unwrap(target[0]) as StormReferenceExpr : null;
        var binding = PrefixBinding.For(name, prefix.Count, first?.Name);
        if(binding.ByReference)
        {
            return binding;
        }

        if(target.Count < prefix.Count)
        {
            return null;
        }

        for(var i = 0; i < prefix.Count; i++)
        {
            if(!SameShape(Unwrap(prefix[i]), Unwrap(target[i])))
            {
                return null;
            }
        }

        return binding;
    }

    private static StormExpression Unwrap(StormExpression element)
    {
        return element is StormLabeledExpr labeled ? labeled.Element : element;
    }

    private static bool SameShape(StormExpression left, StormExpression right)
    {
        return (left, right) switch
        {
            (StormReferenceExpr a, StormReferenceExpr b) => a.Name == b.Name,
            (StormStringLiteralExpr a, StormStringLiteralExpr b) => a.Value == b.Value,
            (StormOneOrMoreExpr a, StormOneOrMoreExpr b) => SameShape(a.Inner, b.Inner),
            (StormZeroOrMoreExpr a, StormZeroOrMoreExpr b) => SameShape(a.Inner, b.Inner),
            (StormOptionalExpr a, StormOptionalExpr b) => SameShape(a.Inner, b.Inner),
            _ => false,
        };
    }
}
