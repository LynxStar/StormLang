using System.Collections.Generic;
using System.Linq;
using Storm.SourceGenerator.Frontend;
using Storm.SourceGenerator.Resolve;

namespace Storm.SourceGenerator.IR;

/// <summary>Resolve traits and their implementation sites after declaration validation.</summary>
public static class TraitIRBuilder
{
    public sealed class BuildResult
    {
        public IReadOnlyList<TraitIR> Traits { get; }
        public IReadOnlyDictionary<string, IReadOnlyList<TraitIR>> RuleTraitBindings { get; }

        // Keep the binding site for diagnostics even when an inline leaf implements
        // a trait on behalf of another rule.
        internal IReadOnlyDictionary<(string Key, TraitIR Trait), StormRuleDecl> Origins { get; }

        public BuildResult(IReadOnlyList<TraitIR> traits,
            IReadOnlyDictionary<string, IReadOnlyList<TraitIR>> ruleTraitBindings)
            : this(traits, ruleTraitBindings, new Dictionary<(string, TraitIR), StormRuleDecl>())
        {
        }

        internal BuildResult(IReadOnlyList<TraitIR> traits,
            IReadOnlyDictionary<string, IReadOnlyList<TraitIR>> ruleTraitBindings,
            IReadOnlyDictionary<(string, TraitIR), StormRuleDecl> origins)
        {
            Traits = traits;
            RuleTraitBindings = ruleTraitBindings;
            Origins = origins;
        }
    }

    public static BuildResult Build(StormGrammar grammar)
    {
        var identifiers = EmittedNames.Of(grammar);
        var declarations = grammar.Declarations.OfType<StormTraitDecl>().ToList();
        var definitions = declarations.ToDictionary(trait => trait.Name);
        var resolved = new Dictionary<string, TraitIR>();

        // Resolve parents before constructing a child, including forward references
        // through multiple levels of composition. Declaration validation rejects cycles.
        TraitIR resolve(string name)
        {
            if(resolved.TryGetValue(name, out var trait))
            {
                return trait;
            }

            var declaration = definitions[name];
            var fields = declaration.Fields.Select(field => new TraitFieldIR(
                field.FieldName, EmittedNames.Of(identifiers, field.TypeName),
                grammar.LookupByName(field.TypeName) is StormTokenDecl or StormHiddenTokenDecl, field.Cardinality)).ToList();
            var parents = declaration.ComposedTraits.Distinct().Select(resolve).ToList();
            return resolved[name] = new TraitIR(EmittedNames.Of(identifiers, name), fields, parents, name);
        }

        var traits = declarations.Select(trait => resolve(trait.Name)).ToList();
        var bindings = new Dictionary<string, List<TraitIR>>();
        var origins = new Dictionary<(string, TraitIR), StormRuleDecl>();
        foreach(var rule in grammar.Declarations.OfType<StormRuleDecl>())
        {
            if(rule.TraitBindings is { Count: > 0 } names)
            {
                bind(rule, names, rule);
            }

            foreach(var alternative in Alternatives(rule))
            {
                var named = alternative as StormNamedAlternative;
                if((named?.Expression ?? alternative) is StormInlineBlockExpr block)
                {
                    var inherited = (rule.TraitBindings ?? []).Concat(named?.TraitBindings ?? []).Distinct().ToList();
                    if(inherited.Count != 0 && grammar.InlineBlocks.Find(block) is { } plan)
                    {
                        propagate(plan, inherited, rule);
                    }
                }
                else if(named?.TraitBindings is { Count: > 0 } local)
                {
                    bind(rule, local, rule, named.AlternativeName);
                }
            }
        }

        return new BuildResult(traits, bindings.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<TraitIR>)pair.Value), origins);

        void propagate(ResolvedBlock block, IReadOnlyList<string> names, StormRuleDecl origin)
        {
            foreach(var arm in block.Arms)
            {
                if(arm.Nested != null)
                {
                    propagate(arm.Nested, names, origin);
                }
                else
                {
                    bind(arm.Target, names, origin);
                }
            }
        }

        void bind(StormRuleDecl target, IReadOnlyList<string> names, StormRuleDecl origin, string? alternative = null)
        {
            alternative ??= (target.Body as StormNamedAlternative)?.AlternativeName;
            var key = EmittedNames.Of(identifiers, target.Name);
            if(alternative != null)
            {
                key += "." + alternative;
            }

            if(!bindings.TryGetValue(key, out var list))
            {
                list = [];
                bindings[key] = list;
            }

            foreach(var name in names)
            {
                var trait = resolved[name];
                if(!list.Contains(trait))
                {
                    list.Add(trait);
                    origins[(key, trait)] = origin;
                }
            }
        }
    }

    internal static IReadOnlyList<StormExpression> Alternatives(StormRuleDecl rule)
    {
        return rule.Body is StormAlternationExpr choice ? choice.Alternatives : [rule.Body];
    }
}