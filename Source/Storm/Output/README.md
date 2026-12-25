# Mist artifact manifest

`ListPlan.Manifest()` orders the artifacts. A descriptor carries a role, logical stem and namespace. The Mist writer adds `.mist` and emits LF-terminated source. These names describe the in-memory output. A generator adapter can decide how to deliver it.

| Role | C# reference | Mist counterpart | Namespace and responsibility |
| --- | --- | --- | --- |
| Runtime | Storm.Runtime.g.cs | Storm.Runtime.mist | Storm.Runtime holds tokens, both stream views and diagnostic entries |
| Ast | G.Ast.g.cs | G.Ast.mist | Consumer namespace holds leaf and list nodes, captures and ordered children |
| Lexer | G.Lexer.g.cs | G.Lexer.mist | Consumer namespace holds TokenKind and GLexer |
| Parser | G.Parser.g.cs | G.Parser.mist | Consumer namespace holds GParser with consumed and farthest positions |

Here `G` is the grammar name from `EmissionContext`. The [shared fixture](../../../Test/Fixtures/Parity/Small.storm) uses `Small` in `Pair.Generated`.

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

The C# tests lower the fixtures and compile the four reference sources in process. Mist tests compare the rendered text with every source in `Test/Storm.Tests/Parity/Generated`, which the test project compiles directly. Both sides check alternating input and observation lines in `Test/Fixtures/Parity/observations.txt`. Each trace contains token names and ordinals, text, offsets, lengths, channels, diagnostic locations and messages, parser positions and the tree in child order. Each side checks slot identity against traversal. `decisions.txt` pairs a rule fragment with its exact lowering diagnostic or `ok`. The Mist shape tests construct the corresponding lowered shapes directly. Changes to either shared file must pass both suites.
