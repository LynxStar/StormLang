# Frontend corpus

`corpus.json` records 153 distinct inputs with C# reference tokens, AST snapshots (including source locations), and exact lexer and parser diagnostic values. Inputs come from `StormLexerTests`, `StormParserTests`, `StormFrontendDiagnosticLocationPropertyTests`, all grammar files in `NamespacedImportParserTests`, and targeted cases for modes, actions, annotations, traits, predicates, inline blocks, regex and character classes. Assertion messages and partial string-concatenation fragments are excluded.

Regenerate from the current C# frontend at the repository root:

```sh
dotnet run --project Test/Fixtures/Frontend/Reference -- "$PWD"
```

The exporter also writes `Test/Storm.Tests/Frontend/Corpus/*.mist`. These are direct token constructors and captured expectations, allowing Mist tests to run without file I/O, a reference assembly, or a comparison process. The exporter fails if the reference cannot parse an input; it does not silently omit exceptions. Corpus regeneration is an explicit maintenance operation, never part of the Mist test run.

| Tests | Tier | Invariant |
| --- | --- | --- |
| `StormLexerTests` and corpus lexer comparison | 1 | Lexemes, kinds, offsets, comments, escapes, annotations, EOF and lexical errors |
| `StormSourceTextTests` | 1 | Every UTF-16 offset, including EOF, maps correctly across LF, CRLF and CR |
| Generated malformed-text diagnostics | 1 | 1,000 deterministic samples retain file, severity, STORM0001 and positive locations |
| Generated trait printing | 1 | 200 direct ASTs preserve field order, names, types, cardinalities and composition |
| `StormParserTests` and corpus parser comparison | 2 | Captured tokens produce equivalent typed ASTs, positions, recovery and exact diagnostics |
| Generated malformed-token diagnostics | 2 | 1,000 deterministic token streams terminate and retain diagnostic locations |
| Generated trait parsing | 2 | 200 direct token streams preserve fields and composed traits |
| `StormRecoveryTests` | 2 | Mode recovery advances; a single opening regex delimiter does not cause a negative slice |
| Full frontend round trips | 3 | 12 cases preserve semantic trees and stable printing across all supported syntax |

All test tiers are declared with runnable xUnit `Trait` metadata. Parser tests use captured or directly constructed tokens; they do not invoke the lexer. Generated properties use fixed seeds and ordinary loops rather than FsCheck shrinking. Round trips exercise the complete frontend at a bounded component tier.

The namespaced-import migration covers the source-file syntax and qualified-reference trees. Generated parser entry points, name resolution and consuming-program behavior remain in the C# suite and the separate output/resolution workstreams. The frontend tests require no generated-parser harness.
