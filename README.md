# Storm

Storm is a C# source generator for `.storm` grammars. It generates a lexer, parser, syntax nodes, and runtime support types for the consuming project.

`Storm.SourceGenerator.csproj` targets `netstandard2.0`. Build and run its self-contained tests with:

```sh
dotnet build Storm.slnx
dotnet test Storm.slnx
```

`Source/Storm` holds the parts of Storm rewritten in Mist. Its [lowering pass](Source/Storm/IR/README.md) builds the existing IR directly from effective Storm grammars and supplies trait bindings to the engine. The [emission engine](Source/Storm/Emit/README.md) builds with `mist build Source/Storm` and is tested with `mist test Test/Storm.Tests` against the same recorded output as the C# engine.

A consumer adds the generator as an analyzer project reference and provides its grammar files as `AdditionalFiles`. The generated `SyntaxNode.Origin` property defaults to `object?`. Consumers that need a strongly typed origin may set the MSBuild property `StormNodeOriginType` to a fully qualified C# type name and expose it through `CompilerVisibleProperty`.

Generated AST captures follow the grammar's child order across labelled references, unlabelled references, and anonymous groups. `Children()` yields canonical owners once; forwarding properties remain readable aliases. Optional captures yield no child when absent. A label on the reference a repetition repeats, such as `rest` in `first:Elem (COMMA rest:Elem)*` or `(rest:Elem)+`, names no property of its own: the list named after the rule, `Elems`, holds every round in order, and a scalar would hold only the last. A labelled reference outside the repetition, like a tuple's required second operand, keeps its property. Parent linking and consumer origin stamping traverse this same child tree.

Unnamed alternatives share the union of their captures. Matching public property names and types remain shared; conflicting types receive numeric name suffixes. Anonymous groups with matching field shapes share their `GroupN` property and struct. A different shape at the same group index receives an alternative suffix, such as `Group0Alternative2` and `RNodeGroup0Alternative2`. The parser records the selected alternative internally so its capture order and ownership determine `Children()`; a manually constructed shared node defaults to the first alternative's plan.

Inside an inline block, Storm parses the prefix once and tries the remaining parts of the arms in source order. Lookahead skips an arm only when its first token cannot match. If an arm fails, the next candidate starts at the end of the shared prefix.

A rule with a named alternative or inline block has an abstract base node. Each named alternative and each leaf arm gets its own subtype. One unnamed sibling is allowed and uses the `Default` prefix, so `rule R = inline P: { Long as Big } | B;` produces `BigRNode` and `DefaultRNode`. Two alternatives that would declare the same type cause error STORM0003. Give them distinct names with `as`.

Inline arms retain the target rule's captures. Structural prefix matching ignores labels, and the parsed values fill the target's own labels. A direct `head:Prefix` reference retains a `Head` prefix node owning its descendants. Both project the shared parsed prefix without parsing it again. This does not extend which prefix structures validation accepts. An arm may itself be an inline block whose prefix rule begins with the enclosing one, by reference or by matching its elements; the nested block parses only what its prefix adds, and each of its arms becomes a node of the enclosing rule exactly as a standalone arm would, with no node for the nested block. Forwarding-only manually constructed aliases remain outside this capture guarantee.

## Parsing rules and reading positions

Each parse owns its cursor, token references, and any memoized results for the duration of the call. **Breaking change** — the generated parser no longer exposes the static properties `LastPosition` and `FarthestPosition`. Use `WithPositions` and read `EndPosition` and `FarthestPosition` from the returned tuple. Calls that only need the node can keep using `ParseExpr`.

Each `ExampleParser.ParseExpr(tokens, diagnostics)` has a counterpart `ExampleParser.WithPositions.ParseExpr(tokens, diagnostics)` returning a named tuple `(ExprNode? Node, int EndPosition, int FarthestPosition)`. Deconstruct it with `var (node, end, farthest) = ExampleParser.WithPositions.ParseExpr(tokens, diagnostics);`. The positions count default-channel tokens from the start of the supplied stream. `EndPosition` is where the rule stopped and `FarthestPosition` includes tokens consumed by alternatives that later backtracked. A failed parse returns a null node with both positions. The tuple keeps its values across subsequent parse calls.

## Tokens and literals

A token expression may name a fragment or another token; either one's pattern is inlined, looked up in the token's own mode before the default mode. A reference that cannot be inlined there, or a cycle of them, is an error.

A string literal in a rule matches the token the lexer produces for its text. That is the earliest default-mode token whose pattern accepts the whole text, because the lexer keeps the longest match and breaks equal-length ties by declaration order. When that token is spelled exactly like the literal it is simply reused. When it is a pattern, such as `token IDENT = [a-z]+;` under `rule Word = "if";`, the parser also requires its lexeme to be the literal's text, so `if` parses as `Word` while `iffy` stays one `IDENT` that `Word` refuses. Left unlabelled, such a literal's node property keeps the name its synthetic token would have, `__SYNTH_if`, apart from any `IDENT` property beside it. Token priorities are unchanged: `IDENT` still matches `if` wherever a rule names `IDENT`. A synthetic token is created only for text no declared token accepts, and a literal whose token is hidden is refused like a rule naming that hidden token.

## Imports

`import "path";` merges the imported file's declarations into the importing file's names. `import "path" as Alias;` makes them reachable from the importing file only as `Alias.Name`. The root and every file it reaches through unnamespaced imports share one set of names, so such a file may use a name another of them declares. A name inside a file reached only through an alias means what it means in that file, its own declarations and its unnamespaced imports, never the root's declaration of the same name, whichever alias reaches the file first; one that means nothing there is reported against that file. A namespaced file's own namespaced imports nest under its alias. A file is resolved once, so two aliases of it, or an alias of a file the root also imports plainly, reach the same declarations rather than copies of them.

Declarations reached only through an alias are generated after the root's, under their qualified name joined with underscores: `L.Foo` becomes `L_FooNode` and `ParseL_Foo`, numbered past any identifier the grammar already uses, so `ParseL_Foo2` when the root itself declares `L_Foo`. Root declarations keep their own names, so adding a namespaced import never renames the root grammar's generated API. Diagnostics name declarations by their qualified names.

Use `ExampleLexer.IsDeclaredIn(TokenKind.IF, "tokens/keywords.storm")` to check which grammar file owns a token kind. Pass a normalized path relative to the root grammar's directory, using `/` for separators and `../` for parent directories. For the root itself, pass its file name, such as `example.storm`. Paths compare case-insensitively, and a token imported through an alias or through several files still belongs to its declaring file. Hidden tokens and tokens declared in lexer modes count. Synthetic literal kinds, end-of-file, error, and unknown kinds return `false` for every path. The answers are independent of import order and token numbering.

## Validation

A trait field requires a matching labelled property on the implementing node, including its token or rule and cardinality. Storm checks the final property names on a shared node and follows composed traits and inline arms to their concrete implementations. For example, with `trait T = x:A;` and token `A`, `rule R : T = (x:A)?;` reports STORM0021 because `X` is nullable. Use `x:A?` in the trait to accept that capture. In `rule R : T = (x:A b:B)?;`, the group owns `X`, so the rule reports STORM0020. A forwarding label on the group itself can satisfy a field when its public property matches.

An alternative that an earlier alternative of the same rule wins on every input it can match is unreachable under ordered choice and is reported as error STORM0006, which stops generation. The proof stops at its conservative limits, so an alternative it cannot settle is not reported.

The proof enumerates the token sequences the later alternative can begin with, one token longer at a time, and looks for an earlier alternative that succeeds on each. It gives up, reporting nothing, when it would need sequences longer than 16 tokens or more than 256 distinct sequences of one length. So in `rule R = A A … A as X | A A … A as Y;`, the second alternative is reported with 16 `A`s and not with 17, and in `rule R = P P … P as X | P P … P as Y;` with `rule P = A as PA | B as PB;` it is reported with 8 `P`s (256 sequences) and not with 9 (512).

A named token is compared by its name and a string literal by its text, and a literal is never taken to differ from another terminal, since it may be the declared token that spells it. A comparison that meets a literal therefore settles nothing: with `token SEMI = ";";`, `rule R = SEMI as A | SEMI as B;` reports `B`, but neither `rule R = ";" as A | SEMI as B;` nor `rule R = SEMI as A | ";" as B;` does, although the lexer gives `";"` the token `SEMI` and `B` can never be chosen. Reaching any of these limits only omits a finding; it never causes one. A finding that an inline block takes part in, whether as the shadowed alternative, as an earlier alternative credited with success on its prefix, or among an inline block's arms, remains a warning, as inline-rule-prefix requirement 5 prescribes.
