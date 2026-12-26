using Storm.SourceGenerator.Diagnostics;
using Storm.SourceGenerator.Resolve;
using Storm.SourceGenerator.Validate;

namespace Storm.SourceGenerator.Tests;

[Trait("Tier", "4")]
public sealed class ResolutionIntegrationFixtureTests
{
    [Fact]
    public void AnImportedInlineBlockRewritesItsPrefixAndArmsBeforeValidation()
    {
        var resolution = Resolve("Valid");
        Assert.True(resolution.Succeeded);
        var grammar = StormGrammar.Build(resolution);
        Assert.True(grammar.Succeeded);
        Assert.Empty(NameResolutionPass.Run(grammar));
        Assert.Empty(InlinePrefixVerification.Verify(grammar));
        Assert.Empty(LeftRecursionPass.Run(grammar));
    }

    [Fact]
    public void AnImportedInlineArmCannotResolveToARootHomonym()
    {
        var resolution = Resolve("Undefined");
        Assert.True(resolution.Succeeded);
        var grammar = StormGrammar.Build(resolution);
        Assert.False(grammar.Succeeded);
        var diagnostic = Assert.Single(grammar.Diagnostics);
        Assert.Equal((StormDiagnosticIds.STORM_UNDEFINED_REFERENCE, StormDiagnosticSeverity.Error,
                "Undefined reference 'Missing' in declaration 'L.Use'", "lib.storm", 3, 1),
            (diagnostic.Id, diagnostic.Severity, diagnostic.Message, diagnostic.FilePath, diagnostic.Line, diagnostic.Column));
    }

    [Fact]
    public void ImportedSyntaxErrorsRetainTheImportedFilePosition()
    {
        var resolution = Resolve("Malformed");
        Assert.False(resolution.Succeeded);
        Assert.Equal(2, resolution.OrderedFiles.Count);
        var diagnostic = Assert.Single(resolution.Diagnostics);
        Assert.Equal((StormDiagnosticIds.STORM_SYNTAX_ERROR, StormDiagnosticSeverity.Error, "lib.storm", 1, 11),
            (diagnostic.Id, diagnostic.Severity, diagnostic.FilePath, diagnostic.Line, diagnostic.Column));
    }

    private static ImportResolutionResult Resolve(string sample)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while(directory is not null && !File.Exists(Path.Combine(directory.FullName, "Storm.slnx"))) { directory = directory.Parent; }

        Assert.NotNull(directory);
        var fixtures = Path.Combine(directory.FullName, "Test", "Fixtures", "Resolution", "Grammars", sample);
        return new StormImportResolver(path => File.Exists(Path.Combine(fixtures, path)) ? File.ReadAllText(Path.Combine(fixtures, path)) : null).Resolve("root.storm");
    }
}