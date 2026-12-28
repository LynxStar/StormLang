using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Storm.SourceGenerator.Frontend;

/// <summary>
/// Formats a <see cref="StormFile"/> AST back to Storm source text.
/// </summary>
public static class StormPrettyPrinter
{
    /// <summary>
    /// Pretty-prints a <see cref="StormFile"/> AST to Storm source text.
    /// </summary>
    public static string Print(StormFile file)
    {
        var sb = new StringBuilder();

        // Grammar declaration
        if(file.GrammarDeclaration is not null)
        {
            _ = sb.Append($"grammar {file.GrammarDeclaration.Name};\n");
            if(file.Imports.Count > 0 || file.Declarations.Count > 0)
            {
                _ = sb.Append('\n');
            }
        }

        // Imports
        for(var i = 0; i < file.Imports.Count; i++)
        {
            var imp = file.Imports[i];
            _ = imp.Alias is not null
                ? sb.Append($"import \"{EscapeString(imp.Path)}\" as {imp.Alias};\n")
                : sb.Append($"import \"{EscapeString(imp.Path)}\";\n");
        }

        if(file.Imports.Count > 0 && file.Declarations.Count > 0)
        {
            _ = sb.Append('\n');
        }

        // Declarations
        for(var i = 0; i < file.Declarations.Count; i++)
        {
            if(i > 0)
            {
                _ = sb.Append('\n');
            }

            _ = sb.Append(PrintDeclaration(file.Declarations[i], indent: ""));
        }

        return sb.ToString();
    }

    private static string PrintDeclaration(StormDeclaration decl, string indent)
    {
        return decl switch
        {
            StormModeDecl mode => PrintModeDecl(mode, indent),
            StormTraitDecl trait => PrintTraitDecl(trait, indent),
            StormRuleDecl rule => PrintRuleDecl(rule, indent),
            StormTokenDecl token => $"{indent}token {token.Name} = {PrintExpression(token.Body)}{PrintActionClause(token.Action)};\n",
            StormFragmentDecl fragment => $"{indent}fragment {fragment.Name} = {PrintExpression(fragment.Body)};\n",
            StormHiddenTokenDecl hidden => $"{indent}hidden token {hidden.Name} = {PrintExpression(hidden.Body)}{PrintActionClause(hidden.Action)};\n",
            _ => throw new NotSupportedException($"Cannot print declaration type '{decl.GetType().Name}'.")
        };
    }

    private static string PrintTraitDecl(StormTraitDecl trait, string indent)
    {
        var sb = new StringBuilder();
        _ = sb.Append($"{indent}trait {trait.Name}");

        _ = sb.Append(PrintTraitList(trait.ComposedTraits));

        if(trait.Fields.Count > 0)
        {
            _ = sb.Append(" = ");

            for(var i = 0; i < trait.Fields.Count; i++)
            {
                if(i > 0)
                {
                    _ = sb.Append(' ');
                }

                var field = trait.Fields[i];
                _ = sb.Append($"{field.FieldName}:{field.TypeName}");
                _ = sb.Append(field.Cardinality switch
                {
                    StormFieldCardinality.One => "",
                    StormFieldCardinality.Optional => "?",
                    StormFieldCardinality.ZeroOrMore => "*",
                    StormFieldCardinality.OneOrMore => "+",
                    _ => throw new NotSupportedException($"Cannot print field cardinality '{field.Cardinality}'.")
                });
            }
        }

        _ = sb.Append(";\n");
        return sb.ToString();
    }

    private static string PrintRuleDecl(StormRuleDecl rule, string indent)
    {
        var sb = new StringBuilder();

        if(rule.IsMemo)
        {
            _ = sb.Append($"{indent}@memo\n");
        }

        _ = sb.Append($"{indent}rule {rule.Name}{PrintTraitList(rule.TraitBindings)} = {PrintExpression(rule.Body)};\n");
        return sb.ToString();
    }

    private static string PrintTraitList(IReadOnlyList<string>? traits)
    {
        return traits is { Count: > 0 } ? $" : {string.Join(", ", traits)}" : "";
    }

    private static string PrintModeDecl(StormModeDecl mode, string indent)
    {
        var sb = new StringBuilder();
        _ = sb.Append($"{indent}mode {mode.Name} {{\n");

        var innerIndent = indent + "    ";
        for(var i = 0; i < mode.Declarations.Count; i++)
        {
            _ = sb.Append(PrintDeclaration(mode.Declarations[i], innerIndent));
        }

        _ = sb.Append($"{indent}}}\n");
        return sb.ToString();
    }

    private static string PrintExpression(StormExpression expr)
    {
        return expr switch
        {
            StormAlternationExpr alt => PrintAlternation(alt),
            StormSequenceExpr seq => PrintSequence(seq),
            StormNamedAlternative named => $"{PrintExpression(named.Expression)} as {named.AlternativeName}{PrintTraitList(named.TraitBindings)}",
            StormInlineBlockExpr block => PrintInlineBlock(block),
            StormLabeledExpr labeled => $"{labeled.Label}:{PrintPostfix(labeled.Element)}",
            StormOptionalExpr opt => $"{PrintPostfix(opt.Inner)}?",
            StormZeroOrMoreExpr zom => $"{PrintPostfix(zom.Inner)}*",
            StormOneOrMoreExpr oom => $"{PrintPostfix(oom.Inner)}+",
            StormGroupExpr group => $"({PrintExpression(group.Inner)})",
            StormPredicateExpr predicate => $"{(predicate.IsNegated ? "!" : "&")}{PrintPostfix(predicate.Inner)}",
            StormStringLiteralExpr str => $"\"{EscapeString(str.Value)}\"",
            StormCharClassExpr cc => cc.Text,
            StormRegexLiteralExpr regex => $"`{regex.Pattern}`",
            StormReferenceExpr refExpr => refExpr.Name,
            StormQualifiedReferenceExpr qref => $"{qref.Qualifier}.{qref.Name}",
            _ => throw new NotSupportedException($"Cannot print expression type '{expr.GetType().Name}'.")
        };
    }

    private static string PrintInlineBlock(StormInlineBlockExpr block)
    {
        var arms = block.Arms.Select(arm =>
        {
            var label = arm.Label == null ? "" : $"{arm.Label}:";
            return $"{label}{PrintExpression(arm.Expression)} as {arm.AlternativeName}";
        });
        return $"inline {PrintExpression(block.Prefix)}: {{ {string.Join(", ", arms)} }}";
    }

    /// <summary>
    /// Prints a postfix-level expression, wrapping in parentheses if needed
    /// to preserve precedence for postfix operators.
    /// </summary>
    private static string PrintPostfix(StormExpression expr)
    {
        return expr switch
        {
            // These need parentheses when used as the inner of a postfix operator
            StormAlternationExpr or StormSequenceExpr or StormNamedAlternative or StormLabeledExpr
                => $"({PrintExpression(expr)})",
            _ => PrintExpression(expr)
        };
    }

    private static string PrintAlternation(StormAlternationExpr alt)
    {
        var sb = new StringBuilder();
        for(var i = 0; i < alt.Alternatives.Count; i++)
        {
            if(i > 0)
            {
                _ = sb.Append(" | ");
            }

            _ = sb.Append(PrintExpression(alt.Alternatives[i]));
        }

        return sb.ToString();
    }

    private static string PrintSequence(StormSequenceExpr seq)
    {
        var sb = new StringBuilder();
        for(var i = 0; i < seq.Elements.Count; i++)
        {
            if(i > 0)
            {
                _ = sb.Append(' ');
            }

            _ = sb.Append(PrintExpression(seq.Elements[i]));
        }

        return sb.ToString();
    }

    private static string PrintActionClause(StormModeAction? action)
    {
        return action switch
        {
            null => "",
            StormPushAction push => $" => push {push.ModeName}",
            StormPopAction => " => pop",
            _ => throw new NotSupportedException($"Cannot print mode action type '{action.GetType().Name}'.")
        };
    }

    private static string EscapeString(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach(var c in value)
        {
            _ = c switch
            {
                '\\' => sb.Append("\\\\"),
                '"' => sb.Append("\\\""),
                '\n' => sb.Append("\\n"),
                '\r' => sb.Append("\\r"),
                '\t' => sb.Append("\\t"),
                _ => sb.Append(c),
            };
        }

        return sb.ToString();
    }
}
