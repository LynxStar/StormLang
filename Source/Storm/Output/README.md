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

- `SyntaxNode` is a concrete class. Mist classes have no virtual members, so its one `Children()` tests for each node in `ListPlan.Nodes()` and each node of the grammars in `ListPlan.Companions`, and reads that node's slots in order. A node type outside the plan has no children, and cannot override `Children()`.
- `Children()` returns a list built when it is called. C# reads the slots as the caller iterates.
- The value types declare a Mist default. A defaulted `Token` has an empty `Lexeme`; C#'s `default(Token)` has a null one.

The general parser attaches spans and hidden trivia. The minimal separated-list example fills only `Span`.

## AST and traits

`AstRenderer.Render(grammars, originType)` takes the `EmissionContext` of each grammar that shares the runtime. It returns one `Storm.Runtime.mist`, whose `Children()` dispatches over all their nodes, and one `G.Ast.mist` per grammar. It reads `AstPlan`, the same declarations the C# `AstEmitter` writes, and those come from the `NodePlanner` captures the parser's slots come from.

Compiled, the nodes have the reference's type names, base types, traits, properties, property types, group fields, nested group structs and obsolete shims. `Children()` returns the same nodes in the same order, each once. Unnamed alternatives share one node with the internal `__StormAlternative` discriminator. Traits are Mist `abstract` declarations, which compile to interfaces.

Differences from C#:

- Mist has no null, and it default-constructs a node property nothing assigns. So a node every parse sets is a constructor argument, in property order and named `firstValue` for `First`. A node some parse can leave out is optional: one inside `?` or `*`, or one that only some unnamed alternatives hold. C# declares both as non-nullable properties that start null. The reflected property types are the same.
- Group structs follow the same rule, and their lists start empty rather than as default arrays.
- A required trait field becomes optional when a bound node can leave it out, as in `rule R : HasBody = A (B body:Body)?;`. Every other bound node keeps its non-optional property and fills the trait's slot explicitly. The Mist compiler adds a public read-only `__` property for each such slot.
- The common base of named alternatives is a concrete class.
- An obsolete shim over an absent group reads as absent, or as an empty list. C# returns a default array for a list, and a present default token for an optional token in an optional group.

Two kinds of name are refused with a message in `Diagnostics`, and then no file is returned:

- a capture named like a `SyntaxNode` member (`Span`, `Parent`, `Origin`, `LeadingHiddenTokens`, `TrailingHiddenTokens`, `Children`, `SetParentLinks`), which Mist cannot redeclare
- a name that is not an ASCII Mist identifier, such as the `__SYNTH_é` of an unlabelled `"é"`

## DFA lexer

Call `LexerRenderer.Render(context)` with a lowered `Storm.Emit.EmissionContext`. It returns the source for `G.Lexer.mist` or an `EmissionError`. Compile it alongside the shared runtime. The list renderer adapts its four lexical symbols to the same IR. The general lexer needs no list or node plan.

`LexerPlan.Build` supplies the declaration-ordered tokens, a shared map for all 65,536 UTF-16 code units and a minimized DFA per mode. The renderer stores runs as decimal `count:value,` pairs, adding one to each value so a missing transition or acceptance encodes as zero. Static initialization expands the runs once into flat `List<int>` tables. The scan indexes a transition at `state * classCount + characterClass`. It keeps the last nonempty acceptance and applies mode actions only after consuming that match. A pop at the base of the stack leaves the default mode active.

`TokenKind` is an enum. Cast its members to `int` for the runtime's `Token.Kind`. `GLexer.GetTokenMode` takes a declared token ordinal. `GLexer.IsHidden` also accepts Error and EndOfFile. The scanner preserves the winning token's entire lexeme for literal guards. The scanner counts CR, LF and CRLF as line breaks. It counts a CRLF pair at the LF even across token boundaries. An unmatched code unit produces one Error and a diagnostic at its starting position.

Pass `true` as the second argument to `LexerRenderer.Render` to emit `GLexer.IsDeclaredIn(kind, grammarFile)`. Its file names are relative to the directory of the root grammar. Synthetic tokens have no declaration file.

## Parser

Call `ParserRenderer.Render(context)` for `G.Parser.mist` or an `EmissionError`. Supply the same lowered `EmissionContext` to the AST and lexer renderers. The parser uses the shared slot, anonymous group and inline projection plans. Compile all four artifacts together. After lexing, call `GParser.ParseRuleName(stream, diagnostics)` for any rule. The result is optional. A successful parse can leave tokens unconsumed.

Pass `true` as the second argument to `ParserRenderer.Render` to include `GParser.WithPositions.ParseRuleName(stream, diagnostics)`. It returns the node, final position and farthest position from one invocation. Inline alternatives keep their grammar order. A token guard can skip a known mismatch, while an arm with no known first token remains eligible at every position.

Each entry creates its own cursor, default-to-all token map, diagnostic state and caches. For plain parse entries, read static `LastPosition` and `FarthestPosition` on the calling thread after the call. They report the most recently completed entry on that thread, in default-channel token indices. A failed attempt restores the cursor, diagnostic count and affected captures. The farthest position retains speculative reads. As in the reference, ordinary token mismatches are silent. An unsuccessful single alternative can leave the cursor partway through its input.

Nodes receive spans and adjacent hidden tokens. Inline arms attach trivia to the wrapper and give the projected inner node the shared span. Consumers can call `SetParentLinks()` and stamp `Origin` after parsing. A parser does neither automatically.

`context.Memoization` selects exactly which rules cache results. Each selected rule has its own dictionary keyed by entry position. Success replays the same node and end position. Failure replays absence and the entry position. An empty plan emits no dictionaries.

## Minimal plan

Call `MistRenderer.Render(plan)` directly. This slice accepts a lowered separated list with one token capture per leaf and an initial leaf followed by zero or more separator/leaf pairs. Supply already resolved public identifiers. The four lexical roles in declaration order are a lowercase keyword, a lowercase ASCII word, a comma or semicolon, and hidden spaces. The longest match wins. The keyword wins an equal-length tie. Hidden tokens retain ordinals and appear only in the complete stream. EndOfFile and Error follow the declarations. A failed pair restores the consumed position while retaining the farthest read.

The test bridge records the namespace and grammar, four name/pattern/channel triples, a leaf rule and its capture, then a list rule and its two slots in `plan.txt`. Slots carry the name, element type and single/append ownership from `NodeSlots`. The C# test checks the rule references, token order, patterns and slots against the lowered grammar. Mist reads the same plan. This list adapter is independent of the general AST and parser renderers.

`RuleShape` carries one lowered alternative and its declaration location for preflight. Represent structural groups with `Group` and mark unlabelled references retained by a field with `HasField`. Represent valid inline prefixes and arm tails in traversal order as sequences. `Inline` denotes an inline expression in an unsupported position. Predicates are opaque. Each alternative reports distinct STORM0008 messages in source order. Add checks to the plan before rendering. Any refusal suppresses the whole manifest. A supported shape alone does not imply this minimal renderer handles its grammar.

## Paired checks

Run from the repository root with the default Mist output directory.

```sh
mist build Source/Storm
mist test Test/Storm.Tests
dotnet test Storm.slnx --filter FullyQualifiedName~Paired
```

`Test/Fixtures/Ast/G.txt` records the compiled nodes of each [emission fixture grammar](../../../Test/Fixtures/Emit/README.md) with shims on: every type, member and trait, what a new node holds, what each shim and trait reads from a filled node, and its children for each alternative. `PairedAstTests` checks the lines against the compiled C# output and `AstParityTests` against `Test/Storm.Tests/Parity/Generated/G.Ast.mist`. The `Unicode` grammar has no file because Mist cannot spell its names. After an intended change to the reference, rewrite them with `STORM_UPDATE_EMIT_FIXTURES=1` and review the diff.

The C# tests lower the fixtures and compile the four reference sources in process. Mist tests compare the rendered text with every source in `Test/Storm.Tests/Parity/Generated`, which the test project compiles directly. Both sides check alternating input and observation lines in `Test/Fixtures/Parity/observations.txt`. Each trace contains token names and ordinals, text, offsets, lengths, channels, diagnostic locations and messages, parser positions and the tree in child order. Each side checks slot identity against traversal. `runtime.txt` pairs an input, with `\r`, `\n` and `\t` escaped, with every token's span and line positions, the default view, diagnostic locations, the bag after a series of truncations, and the linked tree. `runtime-api.txt` lists the public members of every runtime type, read by reflection from both compiled runtimes; the listing omits `static` members, parameterless constructors and whether a class is abstract. `decisions.txt` pairs a rule fragment with its exact lowering diagnostic or `ok`. The Mist shape tests construct the corresponding lowered shapes directly. Changes to any shared file must pass both suites.

The lexer checks also use the Mist, Modes, Literals and Unicode snapshots under `Test/Fixtures/Emit/Grammars`. Each `Test/Fixtures/Parity/G.lexer.txt` pairs inputs with C# reference traces. They include token name, ordinal, mode index (-1 for sentinels), lexeme, span, start and end positions, channel and diagnostics. Both sides escape CR, LF, tab and NUL. The Mist suite compares each compiled lexer file with a fresh rendering and compares the full Mist lexer's decoded DFA tables with the plan.

The parser checks pair each `Rule|input` line in `Test/Fixtures/Parity/G.parser.txt` with the final and farthest positions, ordered diagnostics and a recursive trace of node names, spans and leading and trailing hidden token kinds and spans. Inputs escape CR, LF and trailing spaces as `\r`, `\n` and `\s`. Run `PairedParserTests` with `STORM_UPDATE_EMIT_FIXTURES=1` to refresh the observations from the C# reference. `ParserParityTests` runs the compiled Mist parsers against the same rows. Shapes also runs with an empty plan. The compiled Mist parser must match both the reference snapshot and the result of running memoization analysis on freshly lowered Mist source. `Rounds.storm` exercises nested repeated groups directly against the slot and child contract, independently of C# parser compilation. `Siblings.storm` checks the AST plan directly for an unnamed alternative beside an inline block. The ordinary branch constructs the `Default` subtype and each inline arm constructs its named subtype. `Clash.storm` has captures whose names spell another capture's list builder. The planner reserves a slot's local and builder together, so both captures compile and keep their tokens. `ParserBuilderNameTests` and `PairedParserTests` check them on each side.
