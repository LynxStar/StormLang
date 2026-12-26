# Memoization analysis

`MemoizationAnalysisPass.Run(grammar, diagnostics)` reads a lowered `GrammarIR` and returns the `MemoizationPlan` the parser emitter takes through `EmissionContext`. It selects the same rules, with the same IDs and warnings, as the C# `Analyze/MemoizationAnalysisPass.cs`. The overload without a diagnostic list drops the warnings.

A rule is a candidate for any of these reasons:

- It is on a reference cycle, and some rule of its strongly connected component has more than one alternative or holds a `?`, `*` or `+`. Every rule of the component is then a candidate.
- Two or more top-level alternatives of one parent rule refer to it, at any depth.
- It is annotated with `@memo`.

A candidate without alternatives is not safe to run speculatively and is left out. If it carries `@memo`, the pass appends a STORM0016 warning that names it as written in the grammar. Lowering never produces such a rule. IDs run from 0 without gaps, in declaration order.

`RuleGraph` numbers the rules and collects their edges. `RuleCycles` finds the components. Both keep their pending work in lists, so neither a long chain of rules nor a deep expression uses the call stack.

Two properties of the C# analysis are kept because the plans must agree:

- References inside an inline block, in its prefix or its arms, are not edges and do not count toward shared alternatives.
- A `?`, `*` or `+` inside a predicate does not count as backtracking, although a reference there is an edge.

## Tests

| Tests | Tier | Covers |
| --- | --- | --- |
| `Test/Storm.Tests/Analyze/MemoizationAnalysisTests` | 2 | The cases of `MemoizationAnalysisPassTests`, the two properties above, 50,000-rule chains and deep bodies |
| `Test/Storm.Tests/Analyze/MemoizationPlanProperties` | 2 | `MultiCallerCandidatePropertyTests`, `StormCandidateUnionPropertyTests` and `StormDenseIdAssignmentPropertyTests` as exact plans of 500 random direct-IR grammars, checked against reachability |
| `Test/Storm.Tests/Lowering/MemoPropagationProperties` | 2 | `StormMemoPropagationPropertyTests`: rule count and `IsMemo` propagation over 200 hand-built grammars, without running analysis |
| `Test/Storm.Tests/Lowering/SourceLoweringTests` | 4 | The computed plan and both parsers, memoized and with an empty plan, of each [emission fixture](../../../Test/Fixtures/Emit/README.md), including the full Mist grammar, against the C# recording |

`MemoizationTransparencyPropertyTests` stays in C#, where the emitted parser can be compiled and run. It also runs the `Memoization` fixture with its computed plan and with an empty one and compares trees, positions and diagnostics. The Mist suite emits the same bytes for both parsers of that fixture.
