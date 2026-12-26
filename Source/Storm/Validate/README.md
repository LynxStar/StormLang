# Storm source validation

These passes inspect `Storm.Resolve.StormGrammar` and return diagnostics without changing it. They preserve the current C# reference, including the inline name traversal introduced by MIST-1108 and the MIST-148 reachability severity policy. IR lowering and generator orchestration remain separate.

| Pass | Diagnostics | Location |
| --- | --- | --- |
| `NameResolutionPass.Run` | STORM0004, error, including lexer-only fragments used by rules | Containing declaration |
| `ModeValidationPass.Run` | STORM0011–0013 and STORM0015, errors; STORM0014, warning | Mode or token/rule declaration |
| `LeftRecursionPass.Run` | STORM0005, error, with the cycle path | Cycle entry declaration |
| `InlinePrefixVerification.Verify` | STORM0017 or STORM0004, error | Inline block, or nested block for an enclosing-prefix mismatch |
| `ReachabilityPass.Run` | STORM0006, error for ordinary alternatives; warning when an inline block participates or for inline arms | Rule for ordinary alternatives; block for arms |
| `TraitValidationPass.Run` | STORM0018–STORM0025, error | Trait or rule containing the binding |

Like the C# generator, callers first check import resolution and grammar construction, then run name, mode, left-recursion, inline-prefix and reachability checks in order, stopping on errors. Trait validation runs after those checks succeed. Passes return their own diagnostics; they do not append earlier diagnostics. Ordinary validation locations have no file path, matching the reference. Namespace-only unresolved names are diagnosed during rewriting with the source file path.

Name resolution visits inline prefixes and every arm, including nested blocks and predicates. A missing name or fragment in an arm has the same diagnostic as a standalone reference at the containing declaration. Inline verification checks nominal prefix references or the reference's bounded structural prefix shapes, ignoring labels. Invalid prefixes and arms do not invent left-call edges. The verifier's traversal and its supported shapes remain those of the C# reference.

Left-call analysis computes the least nullability fixed point across all rules before constructing edges and searching cycles. Predicates, optional expressions and zero-or-more repetitions may succeed empty. One-or-more requires a consuming round. Inline bodies contribute the prefix's body and validated arm tails, rather than calls to the prefix or target rule itself. Expansion guards terminate recursive inline analysis.

Ordinary ordered-choice shadowing uses the reference's conservative proof: at most 16 tokens and 256 distinct prefixes at a depth. Recursive or unknown matches and literal/token ambiguities remain undecided. Inline prefixes are opaque to this proof, and inline involvement keeps a finding a warning. Intra-block analysis uses the separate FIRST-3 tail comparison, including the reference's top-level-alternative traversal. The port does not broaden reachability findings. Trait checking preserves composition, field conflicts, binding and alternative checks, inline leaf propagation and the rule that labels inside repetitions do not supply scalar fields.

`StormDiagnosticIds` retains all currently assigned IDs through STORM0025, including IDs owned by later stages. STORM0007 remains unassigned. Import and grammar construction own STORM0001–0003, STORM0009 and STORM0010; the validation passes do not renumber them.

See [the comparison corpus](../../../Test/Fixtures/Resolution/README.md) for provenance, coverage and commands.
