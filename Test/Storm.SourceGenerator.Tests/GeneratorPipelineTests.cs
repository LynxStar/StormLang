using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Storm.SourceGenerator.Diagnostics;
using Storm.SourceGenerator.Generator;

namespace Storm.SourceGenerator.Tests;

public class GeneratorPipelineTests
{
    // ---------------------------------------------------------------
    //  Helpers
    // ---------------------------------------------------------------

    private static GeneratorDriverRunResult RunGenerator(string stormGrammar, string fileName = "Test.storm")
    {
        // Create a minimal compilation
        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            references: new[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location)
            },
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        // Create the generator
        var generator = new StormIncrementalGenerator();

        // Create the additional text for the storm file
        var additionalText = new InMemoryAdditionalText(fileName, stormGrammar);

        // Create and run the driver
        var driver = CSharpGeneratorDriver.Create(generator)
            .AddAdditionalTexts(ImmutableArray.Create<AdditionalText>(additionalText));
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var _);

        return driver.GetRunResult();
    }

    // ---------------------------------------------------------------
    //  Task 13.1: Generator entry point
    // ---------------------------------------------------------------

    [Theory]
    [InlineData("rule R=A as Some | B | \"x\";", "DefaultRNode")]
    [InlineData("rule R=A as Default | B;", "DefaultRNode")]
    [InlineData("rule R=A as Some | B as Some;", "SomeRNode")]
    [InlineData("rule SomeR=A; rule R=A as Some | B;", "SomeRNode")]
    [InlineData("rule P=A; rule T=P B; rule R=inline P: { T as Some } | B as Some;", "SomeRNode")]
    [InlineData("rule P=A; rule Q=P; rule T=Q B; rule R=inline P: { inline Q: { T as Some } as Group } | B as Some;", "SomeRNode")]
    [InlineData("rule P=A; rule T=P B; rule R=inline P: { children:T as Some };", "Children")]
    [InlineData("rule R=someRNode:A as Some | B;", "SomeRNode")]
    public void AmbiguousNodeNamesAreReportedOnTheGrammarBeforeAnySourceIsWritten(string rules, string name)
    {
        var result = RunGenerator("grammar Test;\ntoken A=\"a\"; token B=\"b\";\n" + rules);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(StormDiagnosticIds.STORM_DUPLICATE_NAME, error.Id);
        Assert.Contains(name, error.GetMessage());
        Assert.EndsWith("Test.storm", error.Location.GetLineSpan().Path);
        Assert.Equal(2, error.Location.GetLineSpan().StartLinePosition.Line);
        Assert.Empty(result.GeneratedTrees);
    }

    [Theory]
    [InlineData("(x:A)?", "STORM0021")]
    [InlineData("(x:A b:B)?", "STORM0020")]
    public void TraitRequiresAPublicCaptureOfTheDeclaredType(string body, string diagnostic)
    {
        var result = RunGenerator("grammar Test; token A=\"a\"; token B=\"b\"; trait T=x:A;\nrule R : T = " + body + ";");

        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(diagnostic, error.Id);
        Assert.Contains("'x'", error.GetMessage());
        Assert.EndsWith("Test.storm", error.Location.GetLineSpan().Path);
        Assert.Equal(1, error.Location.GetLineSpan().StartLinePosition.Line);
        Assert.Empty(result.GeneratedTrees);
    }

    [Theory]
    [InlineData("rule R : Child = (x:A)?;", "STORM0021")]
    [InlineData("rule R = A (x:A b:B)? as First : Child | B as Other;", "STORM0020")]
    [InlineData("rule R = (x:A)? as Only : Child;", "STORM0021")]
    [InlineData("rule R : Child = B (x:A)? | A x:A;", "STORM0021")]
    [InlineData("rule R : Child = B (x:A)+;", "STORM0021")]
    [InlineData("rule Elem=A; rule R : Child = B held:(x:A item:Elem)?;", "STORM0020")]
    [InlineData("rule P=B; rule Target=P (x:A)?; rule R : Child = inline P: { Target as Leaf };", "STORM0024")]
    [InlineData("rule P=B; rule Q=A; rule Good=P x:A; rule Bad=Q (x:A)?; rule R : Child = inline P: { Good as Left } | inline Q: { Bad as Right };", "STORM0024")]
    public void InheritedFieldsAreCheckedOnTheConcreteImplementation(string rules, string diagnostic)
    {
        var result = RunGenerator("""
            grammar Test;
            token A="a"; token B="b";
            trait Child : Middle;
            trait Middle : Base;
            trait Base = x:A;

            """ + rules);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(diagnostic, error.Id);
        Assert.Contains("Child", error.GetMessage());
        Assert.EndsWith("Test.storm", error.Location.GetLineSpan().Path);
        Assert.Empty(result.GeneratedTrees);
    }

    [Theory]
    [InlineData("trait T=x:A X:A;", "STORM0025")]
    [InlineData("trait T=iTNode:A;", "STORM0025")]
    [InlineData("trait T : U; trait U : T;", "STORM0025")]
    [InlineData("trait T=x:U; trait U;", "STORM0018")]
    [InlineData("rule R=x:A as Only : Missing;", "STORM0019")]
    public void InvalidTraitDeclarationsStopBeforeGeneration(string declarations, string diagnostic)
    {
        var result = RunGenerator("grammar Test; token A=\"a\"; " + declarations);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(diagnostic, error.Id);
        Assert.EndsWith("Test.storm", error.Location.GetLineSpan().Path);
        Assert.Empty(result.GeneratedTrees);
    }

    [Fact]
    public void SharedNodesImplementInheritedCapturesAndTraverseGroupOwnersAndRepeatedReferencesOnce()
    {
        var result = RunGenerator("""
            grammar Test;
            token A="a"; token B="b"; token C="c"; token D="d";
            token SEP=","; token END=";"; rule Elem=A;
            trait Child : Middle = head:Elem;
            trait Middle : Base;
            trait Base = held:Elem? mark:D?;
            rule R : Child =
                B head:Elem held:(SEP left:Elem right:Elem)? (END rest:Elem)* (mark:D)?
              | C held:(SEP inner:Elem)? head:Elem (END rest:Elem)* (mark:D)?;
            rule Named = head:Elem held:Elem? mark:D? as First : Child | B as Second;
            rule P=B; rule Good=P head:Elem held:Elem? mark:D?;
            rule Wrapper : Child = inline P: { Good as Leaf };
            """);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var consumer = CSharpSyntaxTree.ParseText("""
            using System.Linq;
            using Test.Generated;
            using Storm.Runtime;
            public static class Consumer
            {
                public static bool Check(string input)
                {
                    var diagnostics = new DiagnosticBag();
                    var tokens = TestLexer.Lex(new SourceText("test", input), diagnostics);
                    var node = TestParser.ParseR(tokens, diagnostics);
                    IChildNode trait = node;
                    var children = node.Children().ToArray();
                    if (input == "ba")
                        return children.Length == 1 && trait.Head == children[0] &&
                            trait.Held == null && trait.Mark == null && node.Elems.IsEmpty;
                    if (trait.Mark?.Lexeme != "d" || node.Elems.Length != 2 ||
                        children[^2] != node.Elems[0] || children[^1] != node.Elems[1])
                        return false;
                    if (input[0] == 'b')
                        return children.Length == 5 && children[0] == trait.Head &&
                            children[1] == trait.Held && trait.Held == node.Group0.Value.Left &&
                            children[2] == node.Group0.Value.Right;
                    return children.Length == 4 && children[0] == trait.Held &&
                        trait.Held == node.Inner && children[1] == trait.Head;
                }

                public static IChildNode Named(FirstNamedNode node) => node;
                public static IChildNode Inline(LeafWrapperNode node) => node.Good;
            }
            """);
        var references = new[] { "System.Runtime", "System.Collections", "System.Collections.Immutable", "System.Linq", "System.Text.RegularExpressions" }
            .Select(name => MetadataReference.CreateFromFile(Assembly.Load(name).Location))
            .Append(MetadataReference.CreateFromFile(typeof(object).Assembly.Location));
        var compilation = CSharpCompilation.Create("TraitCaptures", result.GeneratedTrees.Append(consumer), references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));

        var check = Assembly.Load(stream.ToArray()).GetType("Consumer")!.GetMethod("Check")!;
        foreach(var input in new[] { "ba", "ba,aa;a;ad", "c,aa;a;ad" })
        {
            Assert.Equal(true, check.Invoke(null, [input]));
        }
    }

    [Fact]
    public void Generator_SimpleGrammar_ProducesExpectedSourceFiles()
    {
        var grammar = "grammar Test;\ntoken Number = [0-9]+;\nhidden token WS = [ \\t]+;\nrule Start = Number;";

        var result = RunGenerator(grammar);

        // Should produce 4 source files: runtime, AST, lexer, parser
        Assert.True(result.GeneratedTrees.Length >= 4,
            $"Expected at least 4 generated files, got {result.GeneratedTrees.Length}. " +
            $"Diagnostics: {string.Join(", ", result.Diagnostics.Select(d => d.GetMessage()))}");
    }

    [Fact]
    public void Generator_SimpleGrammar_ProducesRuntimeTypes()
    {
        var grammar = "grammar Test;\ntoken Number = [0-9]+;\nrule Start = Number;";

        var result = RunGenerator(grammar);

        var runtimeFile = result.GeneratedTrees
            .FirstOrDefault(t => t.FilePath.Contains("Storm.Runtime"));

        Assert.NotNull(runtimeFile);
        var text = runtimeFile!.GetText().ToString();
        Assert.Contains("namespace Storm.Runtime", text);
        Assert.Contains("SyntaxNode", text);
        Assert.Contains("Token", text);
    }

    [Fact]
    public void Generator_SimpleGrammar_ProducesLexer()
    {
        var grammar = "grammar Test;\ntoken Number = [0-9]+;\nrule Start = Number;";

        var result = RunGenerator(grammar);

        var lexerFile = result.GeneratedTrees
            .FirstOrDefault(t => t.FilePath.Contains("Lexer"));

        Assert.NotNull(lexerFile);
        var text = lexerFile!.GetText().ToString();
        Assert.Contains("TokenKind", text);
        Assert.Contains("Lexer", text);
    }

    [Fact]
    public void Generator_SimpleGrammar_ProducesParser()
    {
        var grammar = "grammar Test;\ntoken Number = [0-9]+;\nrule Start = Number;";

        var result = RunGenerator(grammar);

        var parserFile = result.GeneratedTrees
            .FirstOrDefault(t => t.FilePath.Contains("Parser"));

        Assert.NotNull(parserFile);
        var text = parserFile!.GetText().ToString();
        Assert.Contains("Parser", text);
        Assert.Contains("ParseStart", text);
    }

    [Fact]
    public void Generator_SimpleGrammar_ProducesAstNodes()
    {
        var grammar = "grammar Test;\ntoken Number = [0-9]+;\nrule Start = Number;";

        var result = RunGenerator(grammar);

        var astFile = result.GeneratedTrees
            .FirstOrDefault(t => t.FilePath.Contains("Ast"));

        Assert.NotNull(astFile);
        var text = astFile!.GetText().ToString();
        Assert.Contains("StartNode", text);
    }

    [Fact]
    public void Generator_InvalidGrammar_ReportsDiagnostics()
    {
        // This grammar has a syntax error (missing semicolon)
        var grammar = "grammar Test;\ntoken Number = [0-9]+\nrule Start = Number;";

        var result = RunGenerator(grammar);

        // Should have diagnostics
        Assert.True(result.Diagnostics.Length > 0 || result.GeneratedTrees.Length == 0,
            "Expected diagnostics or no generated output for invalid grammar");
    }

    [Theory]
    [InlineData("&WS", "\" \"")]
    [InlineData("&\" \"", "\" \"")]
    [InlineData("!WS", "\" \"")]
    [InlineData("&(A | WS)", "\" \"")]
    [InlineData("!(A A | A \" \")", "[ ]+")]
    public void AHiddenTokenInLookaheadGetsTheSameErrorAsADirectReference(string lookahead, string pattern)
    {
        var grammar = $"grammar Test; hidden token WS = {pattern}; token A = \"a\"; rule R = ";
        var direct = Assert.Single(RunGenerator(grammar + "WS A;").Diagnostics);
        var result = RunGenerator(grammar + lookahead + " A;");

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(StormDiagnosticIds.STORM_UNSUPPORTED_CONSTRUCT, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(direct.GetMessage(), diagnostic.GetMessage());
        Assert.Empty(result.GeneratedTrees);
    }

    [Theory]
    [InlineData("token")]
    [InlineData("hidden token")]
    public void AnUndefinedPushInAModeIsReportedOnce(string declaration)
    {
        var result = RunGenerator($"grammar Test; token A=\"a\"; mode M {{ {declaration} B=\"b\" => push Lost; }} rule R=A;");

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(StormDiagnosticIds.STORM_UNDEFINED_MODE, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("'Lost'", diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("token EndOfFile=\"e\"; rule R=EndOfFile;", "EndOfFile")]
    [InlineData("mode M { hidden token Error=\"e\"; } rule R=\"r\";", "Error")]
    [InlineData("token value__=\"e\"; rule R=value__;", "value__")]
    [InlineData("token class=\"e\"; rule R=class;", "class")]
    public void ATokenNameUnavailableInTheEnumStopsGeneration(string declarations, string name)
    {
        var result = RunGenerator("grammar Test;\n" + declarations, "grammars/Test.storm");

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(StormDiagnosticIds.STORM_UNSUPPORTED_CONSTRUCT, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains($"'{name}'", diagnostic.GetMessage());
        var location = diagnostic.Location.GetLineSpan();
        Assert.Equal("grammars/Test.storm", location.Path);
        Assert.Equal(1, location.StartLinePosition.Line);
        Assert.Empty(result.GeneratedTrees);
    }

    [Theory]
    [Trait("Tier", "4")]
    [InlineData("rule Start = X | X;", DiagnosticSeverity.Error, false)]
    [InlineData("rule Prefix = X;\nrule Arm = Prefix Y;\nrule Start = inline Prefix: { Arm as Armed } | X;", DiagnosticSeverity.Warning, true)]
    public void AnUnreachableAlternativeWithholdsTheGeneratedSourcesOnlyAsAnError(string rules, DiagnosticSeverity severity, bool published)
    {
        var result = RunGenerator("grammar Test;\ntoken X = \"x\";\ntoken Y = \"y\";\n" + rules);

        var unreachable = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == StormDiagnosticIds.STORM_UNREACHABLE_ALTERNATIVE);
        Assert.Equal(severity, unreachable.Severity);
        Assert.Equal(published, result.GeneratedTrees.Length > 0);
    }

    // ---------------------------------------------------------------
    //  Task 13.2: Determinism
    // ---------------------------------------------------------------

    [Fact]
    public void Generator_DeterministicOutput_IdenticalAcrossRuns()
    {
        var grammar = "grammar Test;\ntoken Number = [0-9]+;\ntoken Ident = [a-zA-Z]+;\nhidden token WS = [ \\t\\n]+;\nrule Expr = Number | Ident;\nrule Start = Expr;";

        var result1 = RunGenerator(grammar);
        var result2 = RunGenerator(grammar);

        Assert.Equal(result1.GeneratedTrees.Length, result2.GeneratedTrees.Length);

        for(var i = 0; i < result1.GeneratedTrees.Length; i++)
        {
            var text1 = result1.GeneratedTrees[i].GetText().ToString();
            var text2 = result2.GeneratedTrees[i].GetText().ToString();
            Assert.Equal(text1, text2);
        }
    }

    [Fact]
    public void Generator_EmptyGrammar_ReportsNoRootGrammarDiagnostic()
    {
        var grammar = "";

        var result = RunGenerator(grammar);

        // An empty grammar has no grammar declaration, so it should report STORM_NO_ROOT_GRAMMAR
        Assert.Contains(result.Diagnostics, d => d.Id == "STORM0009");
    }

    // ---------------------------------------------------------------
    //  InMemoryAdditionalText helper
    // ---------------------------------------------------------------

    private sealed class InMemoryAdditionalText : AdditionalText
    {
        private string text;

        public override string Path { get; }

        public InMemoryAdditionalText(string path, string text)
        {
            Path = path;
            this.text = text;
        }

        public override SourceText? GetText(CancellationToken cancellationToken = default)
        {
            return SourceText.From(text);
        }
    }
}
