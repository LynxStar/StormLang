# Emission fixtures

C# Storm is the reference. `EmissionFixtureTests` checks that it still lowers and emits what is recorded here, and the Mist suite checks that `Source/Storm/Emit` emits the same bytes from the same lowered grammar.

- `Grammars/<Name>/*.storm` is the grammar. `Small` has none because it is `Test/Fixtures/Parity/Small.storm`. `Mist` is an unmodified copy of `Source/Mist/Grammar` from MistLang 018d41dc5dd9b993749c69262fb3f16cedaab106. `Nodes` holds the AST shapes the others lack: self-naming rules, trait fields a node can leave out, deep groups, every shim kind and inherited traits. `Memoization` holds a rule for each reason the memoization analysis selects or passes over one.
- `grammar.ir` is the lowered grammar, in the format below.
- `artifacts.txt` has one line per artifact: name, UTF-8 length, SHA-256. `ast-shims` is the AST with obsolete shims on, and `parser-unmemoized` is the parser without a memoization plan.
- `patterns.txt` has one pattern per line, then its tree with each class's ranges, or the failure and its message.

After an intended change to the C# output, rewrite the files and review the diff:

```sh
STORM_UPDATE_EMIT_FIXTURES=1 dotnet test Storm.slnx --filter FullyQualifiedName~EmissionFixtureTests
```

## grammar.ir

`grammar.ir` records the C# reference graph. The C# `EmissionSnapshot` writes it and the Mist test adapter reads it. Existing engine tests retain this input; `Test/Storm.Tests/Lowering/SourceLoweringTests.mist` instead builds its production graph from the `.storm` files and uses the recorded graph only for comparison. The engine and production lowering do not depend on the recording.

`LoweredTraits` exercises validated source lowering with composed traits, inline trait propagation, named-alternative bindings and namespaced imports that collide with a root rule identifier. The older `Traits` fixture deliberately exercises emission of a model validation refuses (STORM0022 on `Kind`); lowering comparisons retain and characterize it.

Each line is a kind and space-separated fields. Text is `=` followed by its characters, with a space, a backslash and anything outside printable ASCII written as `\` and four hex digits. An absent text is `-`. Flags are `0` or `1`. A definition's id is its position among lines of its kind, so an expression used twice keeps one identity.

| Line | Fields |
| --- | --- |
| `namespace`, `name`, `modes` | text, or the mode names |
| `x` | an expression: `seq`, `alt`, `opt`, `zom`, `oom` with expression ids; `pred` negated, id; `lit`, `cls`, `regex` text; `tok` token id, required text; `ref` rule id; `frag` name, id; `inline` prefix rule, elements, labels, arms |
| `t` | name, expression, hidden, declaration index, synthetic, mode, action (`none`, `pop`, `push=Mode`), display name, root-relative declaration file |
| `r` | name, memo, display name |
| `a` | an alternative: rule, name, expression, labels |
| `i` | a trait: name, composed traits, then name, type, token flag and cardinality of each field |
| `tokens`, `rules`, `traits` | the grammar's own ids, in order |
| `memo` | memoized rule names |
| `bind` | rule or `Rule.Alternative`, then trait ids |

Lists inside a line start with their count. A label is its text and an expression id. An arm is an alternative name, a label, a target rule, a tail expression and its labels.
