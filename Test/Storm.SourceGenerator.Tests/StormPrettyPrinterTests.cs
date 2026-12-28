using Storm.SourceGenerator.Diagnostics;
using Storm.SourceGenerator.Frontend;

namespace Storm.SourceGenerator.Tests;

[Trait("Tier", "1")]
public sealed class StormPrettyPrinterTests
{
    [Fact]
    public void AnInlineBlockSurvivesARoundTrip()
    {
        var file = RoundTrip("""token A="a"; rule P=A; rule Foo=P A; rule R=inline P: { Foo as Arm };""");

        Assert.Equal(["A", "P", "Foo", "R"], file.Declarations.Select(decl => decl.Name));
        var block = Assert.IsType<StormInlineBlockExpr>(file.Declarations[3].Body);
        Assert.Equal(new StormReferenceExpr("P"), block.Prefix);
        Assert.Equal(new StormInlineArm(new StormReferenceExpr("Foo"), "Arm", null), Assert.Single(block.Arms));
    }

    [Fact]
    public void NestedInlineArmsKeepTheirOrderAndLabels()
    {
        var file = RoundTrip("rule R = inline P: { first:Foo as First, second:inline Q: { rest:Bar as Leaf } as Nested, };");

        var block = Assert.IsType<StormInlineBlockExpr>(Assert.Single(file.Declarations).Body);
        Assert.Equal(2, block.Arms.Count);
        Assert.Equal(new StormInlineArm(new StormReferenceExpr("Foo"), "First", "first"), block.Arms[0]);
        Assert.Equal(("second", "Nested"), (block.Arms[1].Label, block.Arms[1].AlternativeName));
        var nested = Assert.IsType<StormInlineBlockExpr>(block.Arms[1].Expression);
        Assert.Equal(new StormReferenceExpr("Q"), nested.Prefix);
        Assert.Equal(new StormInlineArm(new StormReferenceExpr("Bar"), "Leaf", "rest"), Assert.Single(nested.Arms));
    }

    [Fact]
    public void ABindingOnANamedAlternativeSurvivesARoundTrip()
    {
        var file = RoundTrip("""token A="a"; token B="b"; trait T=x:A; rule R=x:A as First : T | B as Second;""");

        Assert.Equal(["A", "B", "T", "R"], file.Declarations.Select(decl => decl.Name));
        var trait = Assert.IsType<StormTraitDecl>(file.Declarations[2]);
        Assert.Equal(new StormTraitField("x", "A", StormFieldCardinality.One), Assert.Single(trait.Fields));
        var rule = Assert.IsType<StormRuleDecl>(file.Declarations[3]);
        Assert.Null(rule.TraitBindings);
        var alternatives = Assert.IsType<StormAlternationExpr>(rule.Body).Alternatives;
        Assert.Collection(alternatives, first =>
        {
            var named = Assert.IsType<StormNamedAlternative>(first);
            Assert.Equal("First", named.AlternativeName);
            Assert.Equal(new StormLabeledExpr("x", new StormReferenceExpr("A")), named.Expression);
            Assert.Equal(["T"], named.TraitBindings);
        }, second => Assert.Equal(new StormNamedAlternative(new StormReferenceExpr("B"), "Second"), second));
    }

    [Fact]
    public void AnUnsupportedSyntaxFormFailsVisibly()
    {
        var expression = new UnhandledExpression();
        var file = new StormFile(null, [], [new StormRuleDecl("R", expression, 0, 1, 1)]);

        var error = Assert.Throws<NotSupportedException>(() => StormPrettyPrinter.Print(file));
        Assert.Contains(nameof(UnhandledExpression), error.Message);
    }

    [Fact]
    public void EveryPrintedLineEndsInLineFeedAlone_WhateverTheHostsNewLine()
    {
        var file = new StormFile(
            new StormGrammarDecl("Printed", 0, 1, 1),
            [new StormImport("lib.storm", "L", 0, 2, 1), new StormImport("tokens.storm", null, 0, 3, 1)],
            [
                new StormFragmentDecl("DIGIT", new StormCharClassExpr("[0-9]"), 0, 4, 1),
                new StormTokenDecl("OPEN", new StormStringLiteralExpr("{"), 0, 5, 1, new StormPushAction("Inner")),
                new StormModeDecl(
                    "Inner",
                    [
                        new StormTokenDecl("CLOSE", new StormStringLiteralExpr("}"), 0, 7, 5, new StormPopAction()),
                        new StormHiddenTokenDecl("WS", new StormCharClassExpr("[ ]"), 0, 8, 5),
                    ],
                    0, 6, 1),
                new StormTraitDecl("Numbered", [new StormTraitField("value", "DIGIT", StormFieldCardinality.OneOrMore)], [], 0, 10, 1),
                new StormRuleDecl(
                    "Thing",
                    new StormSequenceExpr([new StormReferenceExpr("OPEN"), new StormReferenceExpr("CLOSE")]),
                    0, 11, 1, IsMemo: true, TraitBindings: ["Numbered"]),
            ]);

        var printed = StormPrettyPrinter.Print(file);

        Assert.DoesNotContain('\r', printed);
        Assert.Equal(
            "grammar Printed;\n\nimport \"lib.storm\" as L;\nimport \"tokens.storm\";\n\n"
            + "fragment DIGIT = [0-9];\n\ntoken OPEN = \"{\" => push Inner;\n\n"
            + "mode Inner {\n    token CLOSE = \"}\" => pop;\n    hidden token WS = [ ];\n}\n\n"
            + "trait Numbered = value:DIGIT+;\n\n@memo\nrule Thing : Numbered = OPEN CLOSE;\n",
            printed);
    }

    private static StormFile RoundTrip(string input)
    {
        return Parse(StormPrettyPrinter.Print(Parse(input)));
    }

    private static StormFile Parse(string input)
    {
        var source = new StormSourceText("test.storm", input);
        var diagnostics = new List<StormDiagnostic>();
        var tokens = StormLexer.Tokenize(source, diagnostics);
        var file = StormParser.Parse(tokens, source, diagnostics);
        Assert.Empty(diagnostics);
        return file;
    }

    private sealed record UnhandledExpression : StormExpression;
}
