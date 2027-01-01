using System;
using System.Collections.Generic;
using System.Linq;
using Storm.SourceGenerator.Diagnostics;
using Storm.SourceGenerator.Frontend;
using Storm.SourceGenerator.Resolve;

namespace Storm.SourceGenerator.Emit;

/// <summary>Check the actual declarations, including the flattened leaves, before emitting any source.</summary>
internal static class NodeNameValidation
{
    internal static List<StormDiagnostic> Check(StormGrammar grammar, EmissionContext context)
    {
        var diagnostics = new List<StormDiagnostic>();
        var declarations = grammar.Declarations.OfType<StormRuleDecl>().ToDictionary(rule => rule.Name);
        var types = new HashSet<string>(context.Traits.Select(trait => $"I{trait.Name}Node"), StringComparer.Ordinal)
        {
            "SyntaxNode",
        };

        foreach(var rule in context.Grammar.Rules)
        {
            var nodes = context.Nodes[rule];
            var declaration = declarations[rule.DisplayName];

            void report(string message)
            {
                diagnostics.Add(new StormDiagnostic(StormDiagnosticIds.STORM_DUPLICATE_NAME, StormDiagnosticSeverity.Error,
                    message, grammar.DeclarationPaths[declaration], declaration.Line, declaration.Column));
            }

            void declare(string name)
            {
                if(!types.Add(name))
                {
                    report($"Rule '{rule.DisplayName}' would declare the node type '{name}' more than once in this grammar. Give rules and alternatives distinct names.");
                }
            }

            declare(nodes.BaseType);
            foreach(var row in nodes.Rows)
            {
                if(!nodes.Shared)
                {
                    declare(row.TypeName);
                }

                foreach(var property in row.Properties)
                {
                    var name = property.Name;
                    if(name == row.TypeName || name is "Children" or "Span" || (row.Discriminator != null && name == "__StormAlternative"))
                    {
                        report($"Rule '{rule.DisplayName}' cannot declare a capture named '{name}' on '{row.TypeName}'. Choose a different label.");
                    }
                }
            }
        }

        return diagnostics;
    }
}