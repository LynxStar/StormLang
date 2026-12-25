# Storm frontend in Mist

`Source/Storm` is an ordinary Mist library. Its frontend is independent of the generated-parser renderer and regex engine. The C# frontend at the repository root remains the migration reference.

```sh
mist build Source/Storm
mist test Test/Storm.Tests
dotnet test Storm.slnx
```

Use a compiler compatible with published MistLang commit `018d41dc5dd9b993749c69262fb3f16cedaab106` and its recorded Storm submodule `b71f605438263e820b6271123f1eb703af458563`. The installed `mist 0.318.0` binary can predate that source even though both report the same version. Building the published CLI in an isolated directory is sufficient; no system installation or consumer pin needs to change.

## API

Import `Storm.Frontend` and `Storm.Diagnostics`. Construct `StormSourceText(filePath, contents)`, collect diagnostics in a `System.Collections.Generic.List<StormDiagnostic>`, then call `StormLexer.Tokenize(source, diagnostics)` and `StormParser.Parse(tokens, source, diagnostics)`. Tokenization always supplies the final `EndOfFile` token; parsing expects that sentinel. Both stages append to the supplied diagnostic list. `STORM0001` includes severity, message, optional file path, and one-based line and column without a Roslyn dependency.

Offsets count UTF-16 code units. `GetLineAndColumn` accepts offsets in the inclusive range `0..Length` and returns `StormSourceLocation` with `Line` and `Column`. CRLF counts as one newline; lone CR and LF also start a line. Tabs occupy one column.

`StormFile` contains the optional grammar directive, imports, and typed declarations. Expression subclasses retain sequences, alternatives, cardinalities, labels, predicates, qualified names, regex patterns, raw character classes, named alternatives and nested inline arms. Declaration and inline-block positions are retained. Absent aliases, actions and bindings use Mist's `void` value. Constructors take explicit arguments rather than C# optional parameters.

`StormPrettyPrinter.Print(file)` emits parseable grammar text, including named-alternative trait bindings and nested inline blocks. `StormInlineBlockExpr.LeafArms()` flattens nested arms in source order.

Recovery supplies synthetic expected tokens and expression placeholders. Every declaration loop advances or synchronizes. A malformed regex token containing only its opening delimiter is safe to inspect. These recovery guarantees deliberately avoid the C# reference's exception and stalled-loop behavior for those malformed inputs.
