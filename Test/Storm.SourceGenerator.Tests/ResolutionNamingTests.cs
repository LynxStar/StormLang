using Storm.SourceGenerator.Diagnostics;
using Storm.SourceGenerator.Frontend;
using Storm.SourceGenerator.Resolve;

namespace Storm.SourceGenerator.Tests;

[Trait("Tier", "2")]
public sealed class ResolutionNamingTests
{
    [Fact]
    public void TheShortestAliasOwnsADeclarationBeforeANestedAliasReachesIt()
    {
        var grammar = Build(
            ("root/main.storm", new StormFile(new StormGrammarDecl("Test", 0, 1, 1), [Import("a.storm", "A"), Import("leaf.storm", "B")], [])),
            ("root/a.storm", new StormFile(null, [Import("leaf.storm", "Deep")], [new StormRuleDecl("Use", new StormQualifiedReferenceExpr("Deep", "X"), 0, 2, 1)])),
            ("root/leaf.storm", new StormFile(null, [], [new StormTokenDecl("X", new StormStringLiteralExpr("x"), 0, 3, 1)])));

        Assert.True(grammar.Succeeded);
        Assert.Equal(["A.Use", "B.X"], grammar.Declarations.Select(declaration => declaration.Name));
        Assert.Equal("B.X", Assert.IsType<StormReferenceExpr>(grammar.Declarations[0].Body).Name);
        Assert.Same(grammar.LookupByName("B.X"), grammar.LookupByName("A.Deep.X"));
    }

    [Fact]
    public void EqualDeclarationsInDistinctFilesKeepDistinctIdentities()
    {
        var grammar = Build(
            ("root/main.storm", new StormFile(new StormGrammarDecl("Test", 0, 1, 1), [Import("a.storm", "A"), Import("b.storm", "B")], [])),
            ("root/a.storm", new StormFile(null, [], [new StormTokenDecl("X", new StormStringLiteralExpr("x"), 0, 2, 1)])),
            ("root/b.storm", new StormFile(null, [], [new StormTokenDecl("X", new StormStringLiteralExpr("x"), 0, 2, 1)])));

        Assert.True(grammar.Succeeded);
        Assert.Equal(["A.X", "B.X"], grammar.Declarations.Select(declaration => declaration.Name));
        Assert.NotSame(grammar.LookupByName("A.X"), grammar.LookupByName("B.X"));
    }

    [Fact]
    public void CollidingAliasesReportBothQualifiedDeclarationSites()
    {
        var grammar = Build(
            ("root/main.storm", new StormFile(new StormGrammarDecl("Test", 0, 1, 1), [Import("a.storm", "L"), Import("b.storm", "L")], [])),
            ("root/a.storm", new StormFile(null, [], [new StormTokenDecl("X", new StormStringLiteralExpr("x"), 0, 2, 3)])),
            ("root/b.storm", new StormFile(null, [], [new StormTokenDecl("X", new StormStringLiteralExpr("y"), 0, 7, 4)])));

        Assert.False(grammar.Succeeded);
        var diagnostic = Assert.Single(grammar.Diagnostics);
        Assert.Equal((StormDiagnosticIds.STORM_DUPLICATE_NAME, StormDiagnosticSeverity.Error,
                "Duplicate qualified declaration name 'L.X': first declared at 2:3, redeclared at 7:4 in 'root/b.storm'", "root/b.storm", 7, 4),
            (diagnostic.Id, diagnostic.Severity, diagnostic.Message, diagnostic.FilePath, diagnostic.Line, diagnostic.Column));
    }

    private static StormImport Import(string path, string alias)
    {
        return new(path, alias, 0, 1, 1);
    }

    private static StormGrammar Build(params (string Path, StormFile File)[] files)
    {
        var ordered = files.Select(file => new KeyValuePair<string, StormFile>(file.Path, file.File)).ToList();
        return StormGrammar.Build(new ImportResolutionResult(files[0].Path, ordered.ToDictionary(file => file.Key, file => file.Value), ordered, [], true));
    }
}