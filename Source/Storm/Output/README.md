# Mist artifact manifest

`ListPlan.Manifest()` orders the artifacts. A descriptor carries a role, logical stem and namespace. The Mist writer adds `.mist` and emits LF-terminated source. These names describe the in-memory output. A generator adapter can decide how to deliver it.

| Role | C# reference | Mist counterpart | Namespace and responsibility |
| --- | --- | --- | --- |
| Runtime | Storm.Runtime.g.cs | Storm.Runtime.mist | Storm.Runtime holds the shared types described [below](#runtime) |
| Ast | G.Ast.g.cs | G.Ast.mist | Consumer namespace holds leaf and list nodes and their captures |
| Lexer | G.Lexer.g.cs | G.Lexer.mist | Consumer namespace holds TokenKind and GLexer |
| Parser | G.Parser.g.cs | G.Parser.mist | Consumer namespace holds GParser with consumed and farthest positions |

Here `G` is the grammar name from `EmissionContext`. The [shared fixture](../../../Test/Fixtures/Parity/Small.storm) uses `Small` in `Pair.Generated`.

## Runtime

`RuntimeRenderer` writes the whole `Storm.Runtime` surface that the C# `AstEmitter.EmitRuntimeTypes` writes: `TokenChannel`, `SourceSpan`, `LinePosition`, `Token`, `SourceText`, `DiagnosticEntry`, `DiagnosticBag`, `StormRuntimeDiagnostic`, `TokenStream` and `SyntaxNode`. Compiled, its public members have the reference's names, types, accessors and parameters, including `ImmutableArray<Token>` and value-type tokens, so `Token?` is a nullable value. Offsets count UTF-16 code units; lines and columns start at 1.

`ListPlan.OriginType` is the counterpart of `StormNodeOriginType` and defaults to `object`. A `global::` qualifier is dropped because Mist has none.

Differences from C#:

- `SyntaxNode` is a concrete class. Mist classes have no virtual members, so its one `Children()` tests for each node in `ListPlan.Nodes()` and reads that node's slots in order. A node type outside the plan has no children, and cannot override `Children()`.
- `Children()` returns a list built when it is called. C# reads the slots as the caller iterates.
- The value types declare a Mist default. A defaulted `Token` has an empty `Lexeme`; C#'s `default(Token)` has a null one.

The parser below fills `Span` but does not attach hidden trivia to nodes. In C# that is the parser's work, and it belongs to the parser port.

## Minimal plan

Call `MistRenderer.Render(plan)` directly. This slice accepts a lowered separated list with one token capture per leaf and an initial leaf followed by zero or more separator/leaf pairs. Supply already resolved public identifiers. The four lexical roles in declaration order are a lowercase keyword, a lowercase ASCII word, a comma or semicolon, and hidden spaces. The longest match wins. The keyword wins an equal-length tie. Hidden tokens retain ordinals and appear only in the complete stream. EndOfFile and Error follow the declarations. A failed pair restores the consumed position while retaining the farthest read.

The test bridge records the namespace and grammar, four name/pattern/channel triples, a leaf rule and its capture, then a list rule and its two slots in `plan.txt`. Slots carry the name, element type and single/append ownership from `NodeSlots`. The C# test checks the rule references, token order, patterns and slots against the lowered grammar. Mist reads the same plan. General grammar planning and automata are outside this renderer.

`RuleShape` carries one lowered alternative and its declaration location for preflight. Represent structural groups with `Group` and mark unlabelled references retained by a field with `HasField`. Represent valid inline prefixes and arm tails in traversal order as sequences. `Inline` denotes an inline expression in an unsupported position. Predicates are opaque. Each alternative reports distinct STORM0008 messages in source order. Add checks to the plan before rendering. Any refusal suppresses the whole manifest. A supported shape alone does not imply this minimal renderer handles its grammar.

## Paired checks

Run from the repository root with the default Mist output directory.

```sh
mist build Source/Storm
mist test Test/Storm.Tests
dotnet test Storm.slnx --filter FullyQualifiedName~PairedOutputTests
```

The C# tests lower the fixtures and compile the four reference sources in process. Mist tests compare the rendered text with every source in `Test/Storm.Tests/Parity/Generated`, which the test project compiles directly. Both sides check alternating input and observation lines in `Test/Fixtures/Parity/observations.txt`. Each trace contains token names and ordinals, text, offsets, lengths, channels, diagnostic locations and messages, parser positions and the tree in child order. Each side checks slot identity against traversal. `runtime.txt` pairs an input, with `\r`, `\n` and `\t` escaped, with every token's span and line positions, the default view, diagnostic locations, the bag after a series of truncations, and the linked tree. `runtime-api.txt` lists the public members of every runtime type, read by reflection from both compiled runtimes; the listing omits `static` members, parameterless constructors and whether a class is abstract. `decisions.txt` pairs a rule fragment with its exact lowering diagnostic or `ok`. The Mist shape tests construct the corresponding lowered shapes directly. Changes to any shared file must pass both suites.
