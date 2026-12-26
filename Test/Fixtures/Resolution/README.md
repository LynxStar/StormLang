# Resolution and validation comparison fixtures

The current C# Storm tree is the migration reference. The generated Mist factories under `Test/Storm.Tests/Resolution/Corpus` contain direct syntax and effective-grammar inputs; `corpus.json` records the corresponding origin, operation, input factory and exact expected output. Expected diagnostics include ID, severity, message, optional path and one-based coordinates. Grammar snapshots include declaration order, full rewritten syntax, modes, aliases and the declaration index each alias reaches.

Regenerate from the current source and review the diff:

```sh
python3 Test/Fixtures/Resolution/Reference/generate.py /Users/lynxstar/.dotnet/dotnet
```

The script builds an isolated, instrumented copy under `.carbonek/resolution-reference`. It adds observation hooks to return sites; it does not modify the C# reference files. The copied reference uses its netstandard analyzer policy; the net10 fixture host needs nullable comparer parameters to match that host's BCL. The harness runs the original assertions as it captures. FsCheck properties use 24 draws with seed 1065; the normal C# suite retains its original property budgets. Regeneration is deterministic. No installed compiler, external checkout or generated consumer is modified.

| Reference suite | Mist coverage |
| --- | --- |
| `StormImportResolverTests`, `StormGrammarTests` | Callback traversal, missing/duplicate/cyclic imports, relative paths, grammar directives, effective order and name tables |
| `NamespacedImportTests`, `ResolutionNamingTests` | Homonyms, shared files in both alias orders, nested and shortest aliases, duplicates, mode/trait/fragment rewriting and distinct declaration identities |
| `ValidationPassTests` | Names, fragments, qualified references, the focused inline prefix/arm/nested-reference cases, basic recursion and ordered choice |
| `NullableLeftRecursionTests` | All direct-model cases, including predicates, nullable chains, declaration order, qualified calls, invalid inline shapes, inline tails and recursive expansion |
| `InlineBlockReachabilityTests`, `AlternativeShadowingTests` | Siblings and arm tails, depth/width boundaries, greedy repetition, literals, predicates, unknown matches, severity and bounded properties |
| `InlinePrefixVerificationTests` | Nominal, structural, labeled, nested, valid and rejected prefixes and property cases |
| `ModeValidationPassTests` | Default-mode pop policy and explicit returns to default |
| `TraitValidationPassTests`, `StormTraitStructuralSatisfactionPropertyTests`, `NestedInlineTraitPropagationTests` | Binding, type/cardinality satisfaction, composition/conflicts, alternatives, repeated labels and leaf-arm propagation |

Tests declare runnable tiers. Tier 1 covers path normalization and direct mode decisions and comparisons. Tier 2 compares scope construction from supplied syntax and the body-walking validators from already effective models, with no lexer or parser in those tests. It also exhaustively checks 1–5 trait fields at every cardinality for satisfaction, missing fields and wrong types. Tier 3 exercises import traversal through the real frontend and an in-memory callback, including callback read counts. The three `Grammars` directories are shared Tier 4 C#/Mist seam fixtures for a valid imported inline block, an imported arm hidden by a root homonym, and an imported syntax error. No process or compiler runs inside these tests.

Run the current library and complete suites with a compatible CLI as described in [the frontend README](../../../Source/Storm/Frontend/README.md):

```sh
mist build Source/Storm
mist test Test/Storm.Tests
dotnet test Storm.slnx
dotnet format Storm.slnx --verify-no-changes
```

For a focused Mist run, build `Test/Storm.Tests` with Mist, then run `dotnet test Test/Storm.Tests/out/Storm.Tests.csproj --filter FullyQualifiedName~Resolution`. The CLI itself does not accept a test filter. Emitted C# is ignored scratch. The existing MIST-1054 output and emission fixtures remain in the full suite. This slice does not port IR lowering, generated runtime types, generator orchestration or MistLang consumer integration.
