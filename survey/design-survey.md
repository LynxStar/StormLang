# Storm design survey

Reviewed StormLang at `8f43ad5fd55eb4f7720e0dfec14eafa05e7142ac`, the starting commit on 2026-12-28. All survey citations and measurements refer to that revision. For generated code they point to the lines that write it.

**Delivery context, read only.** While the survey ran, main advanced to `dd21944cd4a1ed8ea42216266000d6e8606fd7d9`. Its `README.md:22,36` documents the separate work on `WithPositions` and `IsDeclaredIn`. Both fit the findings below. I use those public names for migration examples. The observed behavior and line references below remain pinned to the earlier snapshot.

**Give each parse its own state first.** It makes positions reliable and gives bounded parsing and failure information a place to live. In parallel, the smallest high-value correctness fix is to separate a literal's text from its generated name. The next priority is sharing the decisions about inline arms and node shapes that currently change which inputs work or whether the generated C# compiles.

## Scope and evidence

I followed the grammar from additional files through the frontend, import resolution, validation, intermediate representation (IR), analysis and emission, including diagnostics and the generated runtime, lexer, parser and syntax tree. I ranked findings by consumer impact, how widely a decision is repeated and what else a fix unlocks. Size means the reach of a change. Small is local to one responsibility, medium crosses a few cooperating parts, large changes a contract across phases or callers.

**Ran** `dotnet build Storm.slnx -c Release` (zero warnings or errors) and `dotnet test Storm.slnx -c Release --no-build --nologo` (954 passed, none skipped). For the probes I used `dotnet fsi` over standard input, Roslyn's generator driver with in-memory additional files, and Release compilation of the generated C# in memory. Where specified I called the frontend or resolver directly. Snippets omit `grammar Test;` on the root. Imported files have no grammar directive. Positions below are zero-based indices into default-channel tokens. A pair such as `1/3` means last position 1 and farthest position 3.

**Read** entries identify the implementation and explain the observations. Recommendations and risks are engineering estimates. Only the two explicitly described parser variants were prototyped. I used the repository's fidelity grammar as input, outside the production code under review. The Mist use case comes from the brief. I did not inspect or run Mist.

## Ranked findings

### 1. The thread owns the last parse

**Ran.** A parser for `token A="a"; rule R=A?;` had eight thread-static fields by reflection. The fidelity grammar emitted nine. On the same thread, parsing `" a<b; "` as `Item` returned `PlainItemNode` at `1/3`. Parsing the same stream as `Elem` then returned `ElemNode` at `1/1`. Holding the first node did nothing to preserve its positions. There were no diagnostics.

**Read.** `Emit/ParserEmitter.cs:29–71` emits one static class per grammar. Each thread holds visible tokens, all tokens, cursor, high-water mark, error flag, diagnostic bag, source path, index map and, when selected, a memo table of earlier rule results. The two public position properties read those fields. Every public entry resets them at `Emit/ParserEmitter.cs:74–100,208–220`. Token access, errors, spans, hidden text and memoization depend on them at `Emit/ParserEmitter.cs:103–205,250–287,504–519`. The remaining save and restore sites are in finding 2. The stream and bag themselves are ordinary objects at `Emit/AstEmitter.cs:126–171`.

Separate threads have separate slots. A later call on the same thread overwrites the observations, and a thread change can expose unrelated values. Until another call or thread exit, even a completed parse can keep arrays, diagnostics and cached trees alive. A nested entry would reset the outer call. I found no callback on this path and did not reproduce reentry or measure retained heap. The production search found no other `ThreadStatic`, `ThreadLocal` or `AsyncLocal` store.

**One owner.** Follow the frontend's per-call state at `Frontend/StormParser.cs:21–58`. Keep the public static entry, create a private parser instance for the call, give it the immutable stream and caller's bag, and make rule and helper calls instance methods. Only that instance advances the cursor and owns the cache. Return the observations by value through the already planned position-returning rule call. This sketch shows the generated entry's internal work.

```csharp
var parse = new ParserState(tokens, diagnostics);
var node = parse.ParseItem();
return (node, parse.Position, parse.Farthest);
```

A node-only caller can keep `TestParser.ParseItem(tokens, diagnostics)`. A caller reading the two statics afterwards instead unpacks `var (node, end, farthest) = TestParser.WithPositions.ParseItem(tokens, diagnostics);` in one expression. A wrapper can discard the positions. Keeping live static getters indefinitely would keep the original dependency.

**Measured cost.** I took the grammar from `Test/Storm.SourceGenerator.Tests/GeneratedParserFidelityTests.cs:23–72`, added the root directive and ran the normal generator. Alongside its parser I compiled a renamed sealed copy with thread attributes and static modifiers removed, allocating one instance per call. Both used the same generated types, initialization, mapping, caching, pre-lexed stream and reused empty diagnostic bag. I compared node type, span length and both positions. These are medians of ten batches alternating which version ran first, after one fifth of a batch of warmup each. I used Stopwatch and per-thread allocation counters on .NET 11.0.1 Arm64 with tiered compilation disabled.

| Rule and input | Calls per batch | Thread state | Fresh instance | Bytes per call, old → new |
| --- | ---: | ---: | ---: | ---: |
| `Outer` on `a<b>,`, retrying memoized `Item` | 100,000 | 1.007 µs | 1.009 µs | 2,512 → 2,592 |
| `List` on 64 copies of `a` joined by comma and space | 4,000 | 28.58 µs | 25.41 µs | 66,752 → 66,832 |

Both variants gave `OpenOuterNode` at `5/5` and `ListNode` at `127/127`. The consistent difference was **80 extra bytes per call**. Timing ranges overlapped substantially (roughly 0.75–1.43 µs and 23.5–36.7 µs across versions). I would budget one allocation and make no speed claim. This excludes lexing, the proposed failure recording and production workloads.

**Size and risk.** Medium for the emitter, large if removing the static API immediately. Check grammars with and without memoization, overlapping calls, failure returns and consumer migration. A caller sharing a mutable bag still needs to control its lifetime.

### 2. Backtracking forgets why a shorter parse won

**Ran.** This is a small analogue of the ambiguous `<` case.

```storm
token ID=[a-z]+; token LT="<"; token GT=">"; token SEMI=";";
rule Args=LT ID GT;
rule Item=ID Args SEMI as Grouped | ID as Plain;
```

| Input | Returned | Last / farthest | Diagnostics |
| --- | --- | --- | ---: |
| `a<b>;` | Grouped | 5 / 5 | 0 |
| `a<b;` | Plain | 1 / 3 | 0 |
| `a<` | Plain | 1 / 2 | 0 |
| `a` | Plain | 1 / 1 | 0 |

On `a<b;`, `Grouped` needed `GT` at the semicolon. The caller gets a successful prefix and two numbers. Neither identifies the failed arm or the expected token. Even failure positions depend on structure. With `token A="a"; token B="b";`, input `a` failed `rule S=A B;` at `1/1` and `rule R=A B as Named;` at `0/1`. On `ab`, `rule AB=A B; rule P=&AB A; rule T=&(A B) A;` succeeded at `1/2` for P and `1/1` for T. Only the rule lookahead actually ate and rewound tokens.

**Read.** Entry always starts at zero and accepts a prefix. `Peek`, `Cur` and `Eat` use the entire stream. Only consumption advances the high-water mark (`Emit/ParserEmitter.cs:76–84,103–126,208–220`). Ordinary mismatches set a local success flag through `Match` and `Leaf` (`Emit/ParserEmitter.Elements.cs:189–256`). The diagnostic helpers at `Emit/ParserEmitter.cs:129–149` do not record those misses. There are several rollback policies.

| Attempt | Where the decision lives |
| --- | --- |
| Single body versus named or multiple alternatives | `Emit/ParserEmitter.cs:223–248,276–345` leaves a failed single body in place, but restores cursor, error and bag for ordered choice. |
| Optional, loop and anonymous group | `Emit/ParserEmitter.Elements.cs:265–352,417–480` also saves scalar captures and list lengths. Loops require progress. |
| Inline choice | `Emit/ParserEmitter.InlineBlock.cs:270–303` restores before another arm in the same group. |
| Lookahead | `Emit/ParserEmitter.cs:409–489,513–519` peeks for tokens, or restores after invoking a rule. |
| Cache and diagnostics | `Emit/ParserEmitter.cs:163–167,250–272` stores node and end, using entry for failure. `Emit/AstEmitter.cs:126–142` truncates the bag. Neither retains an explanation. |

**One call for the consumer.** Extend the planned rule result with an opt-in bounded attempt. Pass the original stream, start and the chosen delimiter's exclusive index. An index distinguishes repeated or nested delimiters. Treat that boundary as virtual EOF for every read, including lookahead and text checks, while preserving absolute spans. Report whether the chosen parse reached the boundary. Leave ordinary prefix parsing alone. For example, stopping before `<` lets the caller take `a` without editing tokens. Stopping before `;` in `a<b;` should report a short match, the missing `GT` and an incomplete range.

Give speculation one checkpoint operation for cursor, error and bag, with generated capture rollback where needed. Keep a separate, optional summary of rejected choices even on success. Record rule, alternative, start, failing index and expected kind or literal at the mismatch. Keep the deepest failure per requested alternative, combine tied expectations, and isolate predicate probes and normal loop termination. On memo hits replay that summary when requested. Partition caches by attempt or include the bound and any interpretation policy in the key. A position-returning call fits this work but cannot by itself recover a discarded failure.

If the caller knows the boundary, one bounded call suffices. If it only learns which `<` matters from the failure, the same operation needs an explicit caller-selected retry policy using that evidence, with a fresh bounded attempt and only the chosen diagnostics committed. A delimiter alone cannot invent a missing token or decide the language's interpretation of `<`.

**Ran a cost probe.** With the fidelity `Item` on `a<b>,` followed by zero or 1,024 semicolons, the ordinary result was Grouped. Replacing token 1 by EOF via `AllTokens.SetItem`, constructing a new stream and parsing gave Plain. So did a fresh instance with limit 1 guarding `Peek` and `Cur` on this path. Over 1,000 calls after warmup, copying used about 2,080 and 251,489 bytes per call respectively. The limited version used 1,216 and 5,312. This isolates a known cut on one grammar. It neither implements general bounded reads nor measures Mist, retry selection or failure tracking.

**Size and risk.** Large. A known boundary adds a comparison per read and constant state. The existing map still takes time and space proportional to stream length (finding 7). Automatic retry can cost another parse. A bounded summary costs work per miss and space per tracked choice and cached summary. A full trace grows with attempts. Test nested choices, equal failures, speculative noise, cache replay and trivia at the cut before relying on this for recovery.

### 3. A generated spelling can change the language

**Ran.** With `rule Plus="+"; rule Word="PLUS";` both rules accepted `+`. Neither accepted `PLUS`, which produced four lexical errors. Reversing the rules made both accept `PLUS` and reject `+` with one lexical error. Independently, `token EndOfFile="e"; rule R=EndOfFile;` produced C# CS0102 and ambiguous references to `TokenKind.EndOfFile`.

**Read.** `IR/LiteralTokens.cs:17–46,49–74` looks up declared winners by text. When there is no winner, `IR/GrammarIRLowering.cs:129–143,375–397,471–521,644–668` uses a display spelling as the lookup key in both collection and lowering. Both strings become `__SYNTH_PLUS`. A declared name can occupy the same key. `IR/ExpressionIR.cs:121–132` can carry a text constraint, but both synthetic references use the same token without one. `Emit/AstEmitter.cs:1094–1097` also uses this spelling for properties. `IR/EmittedNames.cs:16–70` allocates qualified names around existing declarations and generated types. The separate enum and parser naming paths at `Emit/LexerEmitter.cs:39–50,661–680` and `Emit/ParserEmitter.cs:521–524` assume names will still be unique after adding built-ins.

**One home.** Key all literal decisions by exact text. Assign each distinct synthetic token a unique C# name in the same allocation step that reserves declared names and built-ins. Keep the existing friendly stem when free. Reject an impossible public-name collision with a grammar diagnostic. Keep the property's display convention separate from identity.

**Consumer, size and risk.** Medium. Correct matches and newly disambiguated enum names for colliding grammars. Preserve existing noncolliding names and declaration priority. Adding formerly missing tokens can move subsequent ordinals. Check both orders and a declared `__SYNTH_PLUS`.

### 4. Inline dispatch can drop a valid fallback

**Ran.** This grammar gives the second arm a rule reference where the first arm has a token.

```storm
token X="x"; token A="a"; token B="b";
rule P=X; rule Y=A;
rule Long=P A B; rule Short=P Y;
rule R=inline P: { long:Long as Big, short:Short as Small };
```

On `xa`, `ParseR` returned null at `2/2` with no diagnostic. `ParseShort` succeeded. Replacing the last line with `rule R=Long as Big | Short as Small;` returned `SmallRNode`. After the shared `x`, the fast path for `A` tried Long and failed on B. The rule reference Y has no direct token key, so Short was placed in the final `else`, unreachable for A.

**Read.** Several phases decide where the prefix ends and what the remainder can match.

- `Validate/InlinePrefixVerification.cs:142–348` accepts a reference or matching elements ignoring labels. `Validate/LeftCallGraph.cs:159–242` repeats the split and structural comparison before validation. `Generator/StormIncrementalGenerator.cs:271–289` fixes that order.
- `Validate/ReachabilityPass.cs:38–74,85–228,259–394` strips again and compares prefixes up to three tokens. Its early return skips arm analysis when the block is the sole alternative. `Validate/AlternativeShadowing.cs:35–80,215–218,370–373` can credit the prefix alone for an inline warning.
- `IR/GrammarIRLowering.InlineBlocks.cs:19–76,94–118,127–214` lowers fresh prefix and tail expressions into `IR/ExpressionIR.cs:187–236`. `Emit/ParserEmitter.InlineProjection.cs:14–45,55–96` matches those expressions back to target captures. `Emit/ParserEmitter.InlineBlock.cs:25–55,147–172` splits nested prefixes again.
- `Emit/ParserEmitter.InlineBlock.cs:175–303,421–450` buckets known first tokens separately from unknowns. `Emit/ParserEmitter.Elements.cs:189–213` can actually execute both paths.

**One home.** Resolve the split once, keeping the target-to-prefix correspondence, extra nested elements and ordered tails. Allow the early graph check to consume a failed split conservatively. Generate an ordered candidate list for each lookahead that includes every unknown arm in its original position. Only skip a proven mismatch. Keep the warning proof separate from executable dispatch.

**Consumer, size and risk.** Medium to correct dispatch, large to share the split. No calling change. More inputs succeed and an earlier viable arm may win. Unknown tails may require extra attempts. Preserve label ownership, nesting, progress checks and rollback without reparsing a shared prefix.

### 5. The parser and AST disagree on which class to construct

**Ran.** With the X, A, B and P declarations from finding 4, `rule Long=P A; rule R=inline P: { Long as Big } | B;` passed generation. Roslyn reported CS0144 (attempt to construct abstract RNode) and CS1061 (RNode has no B). Separately, `token A="a"; token B="b"; rule R=A as Some | B | "x";` emitted two `DefaultRNode` classes, producing CS0101 and CS0111.

**Read.** `IR/GrammarIRLowering.cs:527–588` clears the outer name for an inline block. `Emit/AstEmitter.Slots.cs:21–37` and `Emit/AstEmitter.cs:287–307,363–440` split into subclasses for a named alternative **or** inline block. `Emit/ParserEmitter.cs:223–246,276–286,302–335,347–376` picks the concrete type by named alternatives alone, then separately decides whether to write the shared node's alternative number. Both paths assign the same fallback name to every unnamed subtype. `IR/EmittedNames.cs:45–70` predicts these names for alias allocation. `Emit/ParserEmitter.InlineBlock.cs:314–316,338–352` recreates arm class and property names.

**One home.** Give each rule a table of concrete alternatives, including flattened arms, the shared or abstract base, unique subtype and member names, and any discriminator. Generate declarations and construction from the same row. Diagnose ambiguous public names before writing C#.

**Consumer, size and risk.** Medium. The first example should construct the already declared `DefaultRNode`. Preserve all compiling subtype names and the first-alternative behavior of manually created shared nodes. Renaming a subtype can break pattern matches.

### 6. Trait checking guesses which captures will be public

**Ran.** Start with `token A="a"; token B="b"; trait T=x:A;`. Both following bindings passed Storm's checks.

| Rule | What compiling the generated C# showed |
| --- | --- |
| `rule R : T = (x:A)?;` | CS0738. The optional parent made X a nullable token. The interface requires Token. |
| `rule R : T = (x:A b:B)?;` | CS0535. X moved into the group, so RNode has no X for ITNode. |

**Read.** `Validate/TraitValidationPass.cs:168–225,227–314,440–496,527–595` walks into optionals, groups and alternatives but reads cardinality from the labelled element alone. `Validate/TraitValidationPass.cs:332–438` and `IR/TraitIRBuilder.cs:96–149,167–235` independently select an inline block and resolve its leaf targets. `IR/TraitIRBuilder.cs:43–94` builds the trait field model. `Generator/StormIncrementalGenerator.cs:185–215` runs satisfaction before lowering has established the node shape.

Actual ownership, grouping and nullability are decided by `Emit/AstEmitter.cs:531–655,795–843`, `Emit/AstEmitter.AnonymousGroups.cs:99–180,379–455,462–528` and `Emit/AstEmitter.Slots.cs:8–96,98–149`. Interfaces use `Emit/AstEmitter.cs:309–337,393–412,1123–1172`. The parser shares slots but reconstructs list and nullable types from C# strings and detects groups again (`Emit/ParserEmitter.Elements.cs:10–54,123–158`). For a shared node with N alternatives, asking for slots once per alternative can rebuild all N shapes N times (`Emit/ParserEmitter.cs:356–358`, `Emit/AstEmitter.Slots.cs:12–28,47–85`).

**One home.** Keep early checks for valid trait names and composition. Resolve propagation once. Compute one typed capture description per alternative after lowering, before structural satisfaction. Include source, member owner, optionality, element type, multiplicity, forwarding and child order. Use it for satisfaction, declarations, assignments and traversal. Render C# types last.

**Consumer, size and risk.** Large. A bad binding should receive a Storm error on the grammar. Existing valid captures and child order should stay intact. Test shared nodes, inherited traits, group aliases and repeated references together. Caching shapes requires freezing the names and flags currently filled in at `Emit/AstEmitter.Slots.cs:66–84` and `Emit/AstEmitter.cs:1178–1215`.

### 7. Hidden text depends on the path that built the node

**Ran.** In the fidelity grammar (`Test/Storm.SourceGenerator.Tests/GeneratedParserFidelityTests.cs:24–32,46–49`), `Head` is an identifier and `<`, `Wide` adds an identifier and `>`, and `Pick` inlines Head. On `" a<b> "`, direct `ParseWide` had one leading and one trailing hidden token. `ParsePick` had both on the wrapper and zero on the Wide child obtained through `Children()`.

**Read.** `Emit/LexerEmitter.cs:509–516,614–636` assigns channels. `Emit/AstEmitter.cs:156–181` filters a default stream and stores trivia on nodes. `Emit/ParserEmitter.cs:78–95` walks both arrays again on every call to recover the index correspondence by span start. `Emit/ParserEmitter.cs:170–205,213–219,361–376` scans adjacent hidden tokens when finishing an ordinary node and again for the returned root. Leading tokens are inserted at the front one by one. `Emit/ParserEmitter.InlineBlock.cs:338–352,361–385` attaches trivia to the wrapper and reconstructed prefix, but sets only the inner target's span.

**One home.** Retain the visible-to-all index as the stream filters tokens. Use a single node finishing operation with start and exclusive end for ordinary nodes, projected targets, prefixes and wrappers. Document which nodes expose boundary trivia. Build leading runs in forward order once.

**Consumer, size and risk.** Medium. A formatter reading a target directly should see the same trivia however it was parsed. A formatter walking both wrapper and target must avoid printing a shared boundary twice. One index per stream trades retained memory for removing a full scan and array per call. Check empty matches, leading and trailing comments and bounded starts.

### 8. Token order survives imports, but the declaring file gets lost

**Ran.** I used `a.storm` with `token A="x";`, `b.storm` with `token B="x";` and root `import "a.storm"; import "b.storm"; rule R=A;`. The first order produced A=0, B=1 and parsed `x`. Reversing the imports gave A=1, B=0, lexed B and failed R. The priority change follows the documented tie rule. A second probe used `token A="a"; rule R=A;` on `ab`. Calling `GetTokenMode` on each token returned 0 for A and threw IndexOutOfRangeException for both Error and EndOfFile.

A third probe put `rule Bad=Missing;` in lib.storm. A plain import produced STORM0004 without a file. Adding `as L` to the import produced STORM0004 for L.Bad at lib.storm line 1 column 1.

**Read.** Three separate facts are involved. A declaration belongs to a file, it has a priority in this grammar, and the generated token kind has an integer value.

- `Frontend/StormSyntax.cs:14–17,55–81` keeps declaration coordinates. `Resolve/ImportScope.cs:40–76,79–95` merges plain imports before local declarations. `Resolve/EffectiveNames.cs:28–52,66–87` adds alias-only owners breadth first and retains each file path. `Resolve/StormGrammar.cs:172–216` uses paths while rewriting, then returns declarations and name maps without the owner paths. The current owner, name and path are assigned on each rewrite at `Resolve/DeclarationRewriter.cs:21–23,37–41,198–224`.
- `IR/GrammarIRLowering.cs:83–108,129–144,383–395` numbers tokens and appends synthetic ones. `IR/TokenIR.cs:16–65` retains display name, mode and index but lacks a file. `Emit/NfaBuilder.cs:244–255`, `Emit/SubsetConstructor.cs:247–270`, `Emit/DfaMinimizer.cs:49–63,279–284` and `IR/LiteralTokens.cs:21–24,49–73` use that order to choose a winner. `Emit/LexerEmitter.cs:39–63,298–299,399–427,491–535,585–636` turns order into enum values, acceptance, modes, actions and channels. The enum adds two more values than the mode table. Runtime tokens at `Emit/AstEmitter.cs:72–92` carry the input span and integer kind. Their input path and `SyntaxNode.Origin` at `Emit/AstEmitter.cs:94–105,175–181` serve other purposes.
- Alias-only errors can use the rewriter's path. Plain references reach `Validate/NameResolutionPass.cs:43–89` with a null path. Also see `Validate/ModeValidationPass.cs:53–64,148–164`, `Validate/LeftRecursionPass.cs:89–98`, `Validate/InlinePrefixVerification.cs:96–131,202–240`, `Validate/ReachabilityPass.cs:52–60,133–142`, `Validate/TraitValidationPass.cs:57–83,440–469`, `IR/GrammarIRLowering.cs:164–174,310–317,615–666,709–728` and `IR/GrammarIRLowering.InlineBlocks.cs:79–88`. `Diagnostics/StormDiagnostic.cs:22–28,51–69` converts a missing path to Location.None.

**One home.** Keep the resolved owner attached through rewriting and lowering for both diagnostics and the planned declaration lookup. That work fits directly here. Keep the effective order as the authoritative priority and derive all kind-indexed tables from the same ordered entries, with an explicit policy for built-ins. The file cannot be inferred from the ordinal.

**Consumer, size and risk.** Medium. The separate lookup lets callers use `TestLexer.IsDeclaredIn(TokenKind.A, "a.storm")` without guessing from numeric ranges. Keep existing order and tie behavior. A stable number across builds is a different promise. Avoid exposing absolute build paths in generated assemblies. Test aliases of the same declaration, synthetic literals, Error and EOF.

### 9. Resolver state leaks across calls, while generation parses files twice

**Ran.** On one `StormImportResolver`, I resolved `a.storm` containing `grammar A; import "missing.storm";`, then `b.storm` containing only `grammar B;`. The first result failed with one file. The second failed with two files and the previous diagnostic. Even the first result now listed two files. Separately the generator emitted four sources for a valid root (`token A="a"; rule R=A;`) alongside an unimported `orphan.storm` containing `token B = ;`. Importing it produced STORM0001 at 1,11 and zero sources.

**Read.** `Resolve/StormImportResolver.cs:11–51,59–105,114–165` keeps visited paths, files, order, diagnostics and a failure flag on the resolver, and hands out the same collections. The generator creates a new resolver per execution, so the reuse problem applies to direct users. `Generator/StormIncrementalGenerator.cs:27–41,54–141` collects all inputs, parses each to discover the root and accumulates unused parse diagnostics. The resolver parses reachable files again. `Resolve/StormGrammar.cs:119–170` repeats the root-count checks over that smaller set. `Generator/StormIncrementalGenerator.cs:143–165` reports the latter stages' diagnostics.

**One home.** Make the reader a fixed dependency, put traversal state inside each Resolve call and return a finished snapshot. Reuse one parsed file and diagnostic set per canonical path. Share a root check with explicit input scope. Preserve discovery across all inputs and report syntax errors for reachable files once.

**Consumer, size and risk.** Small for isolation, medium for sharing parse results. No generated API change. Direct resolver users can keep earlier results. Preserve cycle handling, import order, unreadable-file errors and the distinction between an unused file and a second grammar root.

### 10. Lookahead bypasses the hidden-token check

**Ran.** With `hidden token WS=" "; token A="a";`, `rule R=WS A;` produced STORM0008. On input `" a"`, both `rule R=&WS A;` and `rule R=&" " A;` compiled and failed silently. `rule R=!WS A;` compiled and succeeded despite the leading space. The predicates can see only A.

**Read.** `Validate/NameResolutionPass.cs:126–128` visits the operand. `IR/GrammarIRLowering.cs:709–730,762–807` checks labels and fixed width. `Emit/UnemittableShapes.cs:59–109` rejects a direct hidden reference but stops at predicates. `Emit/ParserEmitter.cs:409–489,504–519` computes token offsets and equal widths again. It reads the filtered channel created by `Emit/AstEmitter.cs:163–170`. The equivalent consuming path is `Emit/ParserEmitter.Elements.cs:189–216`.

**One home.** Lower token lookahead to a validated test with offsets, visible kinds and optional text constraints. Reject hidden operands there even inside a choice. Keep rule lookahead as its own operation. Emit the checked test directly.

**Consumer, size and risk.** Small to close the validation gap, medium to share the test description. Previously constant predicates can become grammar errors. Check negation, text-restricted tokens and equal-width sequences. Matching actual hidden space would require a separate language feature.

### 11. Analysis misses calls inside inline arms

**Ran.** With `token X="x"; token A="a"; token B="b"; rule P=X; rule Y=A; rule Long=P Y B;`, compare these versions.

```storm
rule R=inline P: { Long as Big } | X Y as Small;
```

```storm
rule R=X Y B as Big | X Y as Small;
```

Both returned Small for `xa`. In each, Y can run twice at position 1. The first emitted no memo table and warned STORM0006 that Small was unreachable. The second emitted a table and no such warning. The warning comes from crediting the inline prefix in finding 4. I observed the generated code and result, without measuring a slowdown.

**Read.** `Analyze/MemoizationAnalysisPass.cs:42–91,100–114,168–215,225–266` uses the same reference collector for cycles and repeated calls. It descends through fragments and predicates but has no case for `InlineBlockIR`. The repetition and safety checks at `Analyze/MemoizationAnalysisPass.cs:319–397` have their own child lists. The safety test currently has no positive mandatory-token leaf, consistent with ordinary speculative matches. `IR/ExpressionIR.cs:187–236` holds executable prefix elements and arm tails. `Emit/ParserEmitter.InlineBlock.cs:147–172,306–326` and `Emit/ParserEmitter.Elements.cs:211–213` actually execute them. Compare the child walks at `Emit/UnemittableShapes.cs:23–57`, `Emit/ParserEmitter.InlineProjection.cs:60–86`, `Emit/ParserEmitter.InlineBlock.cs:390–419` and `Emit/ParserEmitter.Elements.cs:417–446`.

**One home.** Expose the executable children of each lowered expression, including the shared prefix once and each ordered tail. Walk those for calls and backtracking. A projected target node does not imply a call to its rule. Keep capture ownership and the left-recursion question of calls before consumption separate.

**Consumer, size and risk.** Medium. Same parse API and expected trees. More rules can qualify for caching, trading memory for fewer repeated attempts. Compare cached and uncached failures, end positions and the proposed failure summaries.

### 12. Mode members are visited twice

**Ran.** `token A="a"; mode M { token B="b" => push Lost; } rule R=A;` produced two identical STORM0013 errors for one push.

**Read.** `Frontend/StormSyntax.cs:123–132` nests declarations in the mode. `Resolve/ImportScope.cs:66–76` also inserts them in the flat list. `Resolve/StormGrammar.cs:183–216` preserves both views and computes mode names. `Validate/ModeValidationPass.cs:17–39,123–164` checks every flat entry and then each mode member again. The pop check rebuilds membership by identity at `Validate/ModeValidationPass.cs:171–225`. Lowering rebuilds it by name at `IR/GrammarIRLowering.cs:52–108,324–373`. `Emit/LexerEmitter.cs:61–88,388–417,585–609` translates names back into indices and actions.

**One home.** Record the enclosing mode when flattening declarations. Use that ordered view for action validation and lowering, retaining syntactic nesting for printing and structural diagnostics.

**Consumer, size and risk.** Small for duplicate errors, medium for the common mapping. One diagnostic per invalid push, no change in lexer API. Preserve default fallback, alias rewriting and token priority.

### 13. Printing can erase valid grammar constructs

**Ran.** I parsed, printed and reparsed `token A="a"; rule P=A; rule Foo=P A; rule R=inline P: { Foo as Arm };`. The printed `rule R = ;` failed to parse. With `token A="a"; token B="b"; trait T=x:A; rule R=x:A as First : T | B as Second;`, the printed rule lost `: T` and still parsed.

**Read.** `Frontend/StormParser.cs:592–616,743–744,771–909` and `Frontend/StormSyntax.cs:294–328` capture both forms. `Frontend/StormPrettyPrinter.cs:56–67,108–126,144–165` handles rule bindings, omits the alternative's bindings and falls back to an empty string for an unknown expression. `IR/TraitIRBuilder.cs:114–133` and `Emit/AstEmitter.cs:393–412` depend on those bindings.

**One home.** Give each supported syntax form an explicit printing case, reuse one binding formatter and fail visibly on an uncovered form. Check round trips against syntax including labels, traits and nested arms.

**Consumer, size and risk.** Small. Normal generation never calls the printer (`Generator/StormIncrementalGenerator.cs:72–84,139–245`). A tool saving its output can currently lose an interface or produce an unreadable file. Preserve precedence and existing formatting for other forms.

### 14. Newline handling differs between the two lexers

**Ran.** With `token A="a"; hidden token WS=[\r\n]+; rule R=A;`, an actual carriage return followed by `a` placed A at line 1 column 2. The frontend lexer on the same two characters placed it at 2,1. Removing WS exercised the generated error path with the same discrepancy. Both agreed on 2,1 after LF and CRLF.

**Read.** `Frontend/StormLexer.cs:168–181,386–387` consults `Frontend/StormSourceText.cs:40–67,74–102`, which recognizes CR, LF and CRLF. `Emit/LexerEmitter.cs:434–442,498–511,518–535` advances only on LF in separate success and error branches. `Emit/AstEmitter.cs:58–92,108–135` publishes those coordinates.

**One home.** Emit one position-advance routine for both branches and specify the same newline cases as the frontend. Account for CR and LF landing in different tokens.

**Consumer, size and risk.** Small. Standalone CR would change token and diagnostic coordinates. Keep offsets and span lengths unchanged and guard against counting CRLF twice.

## What I would keep

These are source observations, with the execution evidence above and the full suite as checks.

- The frontend parser, regex parser and generated lexer already scope their moving state to one invocation (`Frontend/StormParser.cs:38–58`, `Emit/RegexParser.cs:32–57`, `Emit/LexerEmitter.cs:434–454`). The generated tables and mutable static HiddenKinds set describe the grammar. I found no per-input writes to them (`Emit/LexerEmitter.cs:312–367,417–427,510–516,614–636`).
- `Generator/StormIncrementalGenerator.cs:217–245`, `Analyze/MemoizationPlan.cs:43–68` and `Emit/EmissionContext.cs:18–74` pass the selected rules, grammar and traits explicitly. Keep that pattern. The diagnostic IDs and conversion live together in `Diagnostics/StormDiagnosticIds.cs:11–80` and `Diagnostics/StormDiagnostic.cs:35–83`.
- The fixed point for empty matches in `Validate/LeftCallGraph.cs:24–58,68–114` respects the progress requirement for `+` at `Emit/ParserEmitter.Elements.cs:276–304,323–351`. The generated parent linker uses the same `Children()` ownership decisions as a consumer (`Emit/AstEmitter.Children.cs:33–73`, `Emit/AstEmitter.cs:175–195`).
- Some delayed writes are local construction steps. Rule shells keep recursive references valid while alternatives are filled (`IR/RuleIR.cs:18–35`, `IR/GrammarIRLowering.cs:113–126,146–182`). Inline levels receive a frame before emission (`Emit/ParserEmitter.InlineBlock.cs:74–85,147–168`). Automaton builders number states and mark accepting states locally (`Emit/NfaBuilder.cs:15–26,244–255`, `Emit/SubsetConstructor.cs:29–86`). I would encapsulate the list cast and frame initialization if changing those builders. I found no cross-call leak there.

## For the owner

- **Compatibility.** I would migrate position readers to the planned result and retire the static getters at the next permitted breaking release. The owner decides how long old consumers need them.
- **Recovery.** I would ship a caller-chosen exclusive boundary and opt-in failure evidence first. Keep the interpretation of ambiguous `<` with the language owner. Only add automatic retry under an explicit policy if one call must also discover the boundary.
- **Public behavior.** I would preserve token priority, reject impossible public-name collisions, give projected targets the same trivia as direct targets and recognize bare CR. These choices can change generated names, formatter output or diagnostic snapshots for affected consumers.
- **Delivery.** The run forbids pushing to main and asks for survey/design. The configured destination allows only main. I kept the report in one local commit and left both remote branches untouched. Publication needs an unambiguous destination and permission to use it.
