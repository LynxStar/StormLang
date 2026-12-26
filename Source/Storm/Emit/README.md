# Emission engine

This folder is Storm's emission engine in Mist. `StormEmitter.Emit(context)` takes a lowered grammar and returns the four artifacts (`Runtime`, `Ast`, `Lexer`, `Parser`), or an `EmissionError`. The text it writes is C#, byte for byte what the C# `Emit/` writes, so consumers see no difference. `Output/` is the separate contract for Mist-target text; its `AstRenderer` reads the same `AstPlan`.

| Concern | Mist | C# reference |
| --- | --- | --- |
| Patterns and ranges | `RegexParser`, `CharRange` | `RegexParser`, `CharRange`, `NfaBuilder.ParseCharClassRanges` |
| Automata | `Nfa`, `NfaBuilder`, `SubsetConstructor`, `DfaMinimizer`, `EquivalenceClassComputer` | the same names |
| Lexer tables | `LexerPlan` (modes, unified classes, flat tables) | `LexerEmitter` |
| Node planning | `AstPlan`, `AnonymousGroups`, `NodePlan`, `NodePlanner`, `ObsoleteShim`, `CaptureType` | `AstEmitter.*` |
| Refusals | `UnemittableShapes` | `UnemittableShapes` |
| Inline blocks | `InlineProjection`, `InlineLevel` | `ParserEmitter.InlineBlock`, `.InlineProjection` |
| C# rendering | `AstEmitter`, `LexerEmitter`, `ParserEmitter`, `ElementWriter`, `InlineBlockWriter`, `TokenMatching`, `CSharpText`, `CodeWriter`, the `*Source` texts | `AstEmitter`, `LexerEmitter`, `ParserEmitter`, `CodeWriter` |

The plans hold no C# type text; `CSharpText` spells a `CaptureType`. The AST and the parser read the same `NodePlanner` result, so they cannot disagree about a property. `IR/LiteralTokens` asks the same `Nfa` the lexer tables are built from.

## Errors

Mist has no `throw`, so a failure is a return value with the reference's message.

| C# exception | `EmissionErrorKind` |
| --- | --- |
| `FormatException` | `InvalidPattern` |
| `NotSupportedException` | `UnsupportedExpression` |
| `InvalidOperationException` | `InvalidStructure` |

A caller that must throw maps the kind back at its own boundary.

## Differences from C#

- Lines always end in a line feed. C# uses the platform's newline.
- A predicate that is neither a token test nor a rule reference returns `InvalidStructure`. C# fails with an `InvalidCastException`. Lowering refuses such a predicate first.
- State indexes are not narrowed to `short` while planning. C# wraps silently above 32,767 states; here the emitted table would not compile.

## Build and test

The sources need a Mist compiler with compound assignment, which `Output/` uses. MistLang `main` at 018d41dc (0.318.0) builds them.

```sh
mist build Source/Storm
mist test Test/Storm.Tests
dotnet test Storm.slnx
```

[The shared fixtures](../../../Test/Fixtures/Emit/README.md) hold both implementations to the same recorded output.
