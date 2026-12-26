# Storm lowering in Mist

`GrammarIRLowering.Lower(grammar)` consumes an effective `Storm.Resolve.StormGrammar` after resolution and validation. Its `LoweringResult` contains the `GrammarIR`, diagnostics, and `Succeeded`. Errors leave `Grammar` absent. Lowering performs no file I/O and reads no recorded IR. Use `StormImportResolver.Resolve` and `StormGrammar.Build` for source input, followed by the validation passes described in [Validate](../Validate/README.md).

Tokens keep declaration order, with dense `DeclarationIndex` values. Fragments and token references inside token patterns become `InlineFragmentIR` nodes. Lookup checks the token's mode before the default mode; unresolved references and pattern cycles are refused. Modes and push actions use the same emitted identifier mapping as declarations. Hidden flags, display names, and `IsMemo` annotations survive lowering.

Rules are allocated once with empty alternative lists. Lowering fills those lists in place, so forward, recursive, and mutually recursive `RuleRefIR` edges keep their final targets. Rule order is declaration order. Lowering preserves the inputs to [memoization analysis](../Analyze/README.md) without selecting memoized rules.

Rule literals ask the existing `LiteralTokens` for the earliest default-mode token whose complete pattern accepts the text. That class uses `Storm.Emit.NfaBuilder` and `Nfa`, the same implementation used for lexer generation. A pattern match keeps a lexeme constraint; an exact spelling needs none. Each use receives a distinct expression object pointing to the shared token. Only an unaccepted literal creates a synthetic token, after explicit tokens. Hidden winners remain hidden and are refused by the existing unemittable-shape checks. If NFA construction returns an `EmissionError` during literal selection, lowering reports its message as STORM0008 instead of returning a partial grammar.

Named alternatives and field labels retain expression identity. Unlabelled nested sequences flatten; labelled groups remain intact for shape validation. Predicates must contain a rule reference or a fixed-width token expression and cannot supply labelled children. Inline blocks resolve their prefix and arm targets, preserve prefix labels, strip a leading prefix reference or its inline elements, and lower the remaining labels and tail. Nested blocks keep their own prefixes and source-order leaf arms. Unresolved inline targets retain the block's source coordinates.

`TraitIRBuilder.Build(grammar)` consumes the same validated effective model. Its result supplies `Traits` and `RuleTraitBindings` directly to `EmissionContext`. It resolves field types and cardinalities, composition in the reference's two declaration-order passes, rule bindings, inline-leaf propagation, deduplication, and `Rule.Alternative` bindings. Qualified identifiers avoid both root names and generated node/interface type names. Existing public IR constructors and renderer inputs are unchanged.

## Verification boundaries

[The lowering tests](../../../Test/Storm.Tests/Lowering) construct effective declarations directly for local invariants (Tier 2), including the equivalents of `GrammarIRLoweringTests`, `InlineBlockIRLoweringTests`, `RuleLiteralTokenReuseTests`, regex preservation, trait field type properties, and lowering's declaration-order and memo-annotation inputs to the dense-ID property. Diagnostic tests exercise the pass that reports them without parsing source. High-iteration checks remain at this tier.

`SourceLoweringTests` compares the source → resolve → validate → lower → emit seam (Tier 4) over the shared emission grammars, including the full Mist grammar. It compares token/rule order, flags, modes, names, graph identity, labels, inline blocks, traits and bindings with the recorded C# graph. The engine receives only the newly lowered graph, built traits and the memoization plan computed from that graph. Runtime, AST with and without shims, lexer, and parser bytes are checked against C# fingerprints. The parser is compared twice: with the computed plan, and with an explicit empty plan against the recorded unmemoized output.

The historical `Traits` emission fixture binds a trait on `Kind`, a rule with named alternatives. Both validation implementations refuse it with STORM0022. The comparison characterizes that refusal and still lowers the effective model to retain the original emitter evidence. `LoweredTraits` supplies valid source coverage for composed traits, inline propagation, alternative bindings, imported trait field types and qualified-name collision handling. All other seam cases must pass validation without errors.

Recorded IR remains available to the existing emitter tests and acts only as an expected result in the lowering comparison. It is not a production input. Build and run with the compatible compiler documented in [Frontend](../Frontend/README.md):

```sh
mist build Source/Storm
mist test Test/Storm.Tests
dotnet test Storm.slnx
dotnet format Storm.slnx --verify-no-changes
git diff --check
```
