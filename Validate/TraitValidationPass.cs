using System.Collections.Generic;
using System.Linq;
using Storm.SourceGenerator.Diagnostics;
using Storm.SourceGenerator.Emit;
using Storm.SourceGenerator.Frontend;
using Storm.SourceGenerator.IR;
using Storm.SourceGenerator.Resolve;

namespace Storm.SourceGenerator.Validate;

public static class TraitValidationPass
{
    // Standalone callers get the same two stages as the generator. The generator
    // supplies its existing lowered context so there is only one capture plan.
    public static List<StormDiagnostic> Run(StormGrammar grammar)
    {
        var diagnostics = CheckDeclarations(grammar);
        if(diagnostics.Count != 0 || !grammar.Declarations.OfType<StormTraitDecl>().Any())
        {
            return diagnostics;
        }

        var lowering = GrammarIRLowering.Lower(grammar);
        if(lowering.Grammar == null)
        {
            return lowering.Diagnostics.ToList();
        }

        var traits = TraitIRBuilder.Build(grammar);
        var context = new EmissionContext("", "", lowering.Grammar, traits: traits.Traits,
            ruleTraitBindings: traits.RuleTraitBindings, emitObsoleteShims: false);
        return CheckCaptures(grammar, context, traits);
    }

    internal static List<StormDiagnostic> CheckDeclarations(StormGrammar grammar)
    {
        var diagnostics = new List<StormDiagnostic>();
        var traits = grammar.Declarations.OfType<StormTraitDecl>().ToDictionary(trait => trait.Name);
        var visiting = new HashSet<string>();
        var checkedFields = new Dictionary<string, Dictionary<string, StormTraitField>>();
        foreach(var trait in traits.Values)
        {
            _ = collectFields(trait);
        }

        foreach(var rule in grammar.Declarations.OfType<StormRuleDecl>())
        {
            var alternatives = TraitIRBuilder.Alternatives(rule);
            if(rule.TraitBindings is { Count: > 0 } bindings)
            {
                checkNames(bindings, rule, $"rule '{rule.Name}'");
                if(rule.Body is StormAlternationExpr && alternatives.Any(alt => alt is StormNamedAlternative))
                {
                    error(rule, StormDiagnosticIds.STORM_TRAIT_MULTI_ALT,
                        $"Rule '{rule.Name}' has named alternatives and cannot bind traits");
                }
            }

            foreach(var named in alternatives.OfType<StormNamedAlternative>())
            {
                if(named.TraitBindings is { Count: > 0 } local)
                {
                    checkNames(local, rule, $"alternative '{named.AlternativeName}' of rule '{rule.Name}'");
                }
            }
        }

        return diagnostics;

        void error(StormDeclaration declaration, string id, string message)
        {
            diagnostics.Add(new StormDiagnostic(id, StormDiagnosticSeverity.Error, message,
                grammar.DeclarationPaths[declaration], declaration.Line, declaration.Column));
        }

        void checkNames(IReadOnlyList<string> names, StormRuleDecl rule, string site)
        {
            foreach(var name in names)
            {
                if(!traits.ContainsKey(name))
                {
                    error(rule, StormDiagnosticIds.STORM_TRAIT_BINDING_UNRESOLVED,
                        $"Trait binding '{name}' on {site} cannot be resolved to a declared trait");
                }
            }
        }

        Dictionary<string, StormTraitField> collectFields(StormTraitDecl trait)
        {
            if(checkedFields.TryGetValue(trait.Name, out var cached))
            {
                return cached;
            }

            var fields = new Dictionary<string, StormTraitField>();
            if(!visiting.Add(trait.Name))
            {
                error(trait, StormDiagnosticIds.STORM_TRAIT_FIELD_CONFLICT,
                    $"Trait '{trait.Name}' participates in a composition cycle");
                return fields;
            }

            foreach(var name in trait.ComposedTraits)
            {
                if(!traits.TryGetValue(name, out var parent))
                {
                    error(trait, StormDiagnosticIds.STORM_TRAIT_COMPOSED_UNRESOLVED,
                        $"Trait '{trait.Name}' composes '{name}' which is not a declared trait");
                    continue;
                }

                foreach(var field in collectFields(parent).Values)
                {
                    merge(field);
                }
            }

            var own = new HashSet<string>();
            foreach(var field in trait.Fields)
            {
                if(grammar.LookupByName(field.TypeName) is not (StormRuleDecl or StormTokenDecl or StormHiddenTokenDecl))
                {
                    error(trait, StormDiagnosticIds.STORM_TRAIT_FIELD_UNRESOLVED,
                        $"Trait field type '{field.TypeName}' in trait '{trait.Name}' cannot be resolved to a token or rule");
                }

                var member = CapturePlan.PascalCase(field.FieldName);
                if(!own.Add(member))
                {
                    error(trait, StormDiagnosticIds.STORM_TRAIT_FIELD_CONFLICT,
                        $"Trait '{trait.Name}' declares the member '{member}' more than once");
                }

                merge(field);
            }

            _ = visiting.Remove(trait.Name);
            return checkedFields[trait.Name] = fields;

            void merge(StormTraitField field)
            {
                if(fields.TryGetValue(field.FieldName, out var existing) &&
                    (existing.TypeName != field.TypeName || existing.Cardinality != field.Cardinality))
                {
                    error(trait, StormDiagnosticIds.STORM_TRAIT_FIELD_CONFLICT,
                        $"Trait '{trait.Name}' has conflicting definitions for field '{field.FieldName}' from composed traits");
                }

                fields[field.FieldName] = field;
            }
        }
    }

    internal static List<StormDiagnostic> CheckCaptures(StormGrammar grammar, EmissionContext context, TraitIRBuilder.BuildResult traits)
    {
        var diagnostics = new List<StormDiagnostic>();
        foreach(var trait in context.Traits)
        {
            var name = $"I{trait.Name}Node";
            if(trait.Fields.Any(field => CapturePlan.PascalCase(field.FieldName) == name))
            {
                var declaration = grammar.LookupByName(trait.DisplayName)!;
                diagnostics.Add(new StormDiagnostic(StormDiagnosticIds.STORM_TRAIT_FIELD_CONFLICT, StormDiagnosticSeverity.Error,
                    $"Trait '{trait.DisplayName}' cannot declare a member named after its interface '{name}'",
                    grammar.DeclarationPaths[declaration], declaration.Line, declaration.Column));
            }
        }

        foreach(var rule in context.Grammar.Rules)
        {
            var nodes = context.Nodes[rule];
            if(nodes.Shared)
            {
                check(rule, rule.Name, null, nodes.Rows.SelectMany(row => row.Properties));
            }
            else
            {
                foreach(var row in nodes.Rows.Where(row => row.Arm == null))
                {
                    check(rule, row.TraitKey(rule.Name), row.Alternative.AlternativeName, row.Properties);
                }
            }
        }

        return diagnostics;

        void check(RuleIR rule, string key, string? alternative, IEnumerable<Capture> members)
        {
            if(!context.RuleTraitBindings.TryGetValue(key, out var bindings))
            {
                return;
            }

            // Fields must be labelled and public on this class. A group field, a
            // generated list or a suffixed property cannot implement the interface.
            var properties = members.Where(member => member.Label != null && member.Name == CapturePlan.PascalCase(member.Label))
                .ToLookup(member => member.Label);
            foreach(var trait in bindings)
            {
                var origin = traits.Origins[(key, trait)];
                var site = alternative == null ? $"Rule '{rule.DisplayName}'"
                    : $"Alternative '{alternative}' of rule '{rule.DisplayName}'";
                foreach(var field in trait.AllFields())
                {
                    var candidates = properties[field.FieldName];
                    var expected = CaptureType.For(field);
                    if(candidates.Any(candidate => candidate.Type == expected))
                    {
                        continue;
                    }

                    if(origin.Name != rule.DisplayName)
                    {
                        report(StormDiagnosticIds.STORM_TRAIT_INLINE_ARM_UNSATISFIED,
                            $"Inline arm target rule '{rule.DisplayName}' does not satisfy trait '{trait.DisplayName}' bound on rule '{origin.Name}'");
                        break;
                    }

                    if(candidates.FirstOrDefault() is { } actual)
                    {
                        report(StormDiagnosticIds.STORM_TRAIT_FIELD_MISMATCH,
                            $"{site} field '{field.FieldName}' has type '{Signature(actual.Type)}' but trait '{trait.DisplayName}' requires '{Signature(expected)}'");
                    }
                    else
                    {
                        report(StormDiagnosticIds.STORM_TRAIT_FIELD_MISSING,
                            $"{site} binds trait '{trait.DisplayName}' but is missing field '{field.FieldName}'");
                    }
                }

                void report(string id, string message)
                {
                    diagnostics.Add(new StormDiagnostic(id, StormDiagnosticSeverity.Error, message,
                        grammar.DeclarationPaths[origin], origin.Line, origin.Column));
                }
            }
        }
    }

    private static string Signature(CaptureType type)
    {
        var suffix = type.Cardinality switch
        {
            StormFieldCardinality.Optional => "?",
            StormFieldCardinality.ZeroOrMore => "*",
            StormFieldCardinality.OneOrMore => "+",
            _ => "",
        };

        return (type.Symbol ?? "token choice") + suffix;
    }
}