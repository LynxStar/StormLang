using System.Security.Cryptography;
using System.Text;
using Storm.SourceGenerator.Analyze;
using Storm.SourceGenerator.Emit;
using Storm.SourceGenerator.IR;
using Storm.SourceGenerator.Resolve;

namespace Storm.SourceGenerator.Tests;

/// <summary>
/// Holds the shared emission fixtures to what this implementation lowers and emits. The Mist suite compares its own
/// engine with the same files. STORM_UPDATE_EMIT_FIXTURES=1 rewrites them.
/// </summary>
public sealed class EmissionFixtureTests
{
    private static readonly string Root = Path.Combine(RepositoryRoot(), "Test", "Fixtures", "Emit");

    private static readonly bool Updates = Environment.GetEnvironmentVariable("STORM_UPDATE_EMIT_FIXTURES") == "1";

    public static TheoryData<string> Grammars => [.. Directory.GetDirectories(Path.Combine(Root, "Grammars")).Select(folder => Path.GetFileName(folder)!).Order(StringComparer.Ordinal)];

    [Theory]
    [Trait("Tier", "3")]
    [MemberData(nameof(Grammars))]
    public void AGrammarFixtureRecordsTheReferenceLoweringAndArtifacts(string grammar)
    {
        var folder = Path.Combine(Root, "Grammars", grammar);
        var production = Production(grammar);
        EmissionContext context(bool shims, bool memoized)
        {
            return new EmissionContext(production.ConsumerNamespace, production.GrammarName, production.Grammar, memoized ? production.Memoization : null, production.Traits, production.RuleTraitBindings, shims);
        }

        Check(Path.Combine(folder, "grammar.ir"), EmissionSnapshot.Write(production));
        Check(Path.Combine(folder, "artifacts.txt"), string.Concat(
            Fingerprint("runtime", AstEmitter.EmitRuntimeTypes()),
            Fingerprint("ast", AstEmitter.EmitAstNodes(production)),
            Fingerprint("ast-shims", AstEmitter.EmitAstNodes(context(shims: true, memoized: true))),
            Fingerprint("lexer", LexerEmitter.Emit(production)),
            Fingerprint("parser", ParserEmitter.Emit(production)),
            Fingerprint("parser-unmemoized", ParserEmitter.Emit(context(shims: false, memoized: false)))));
    }

    internal static EmissionContext Production(string grammar)
    {
        var folder = Path.Combine(Root, "Grammars", grammar);
        var shared = Path.Combine(RepositoryRoot(), "Test", "Fixtures", "Parity", grammar + ".storm");
        var root = File.Exists(shared)
            ? shared
            : Directory.GetFiles(folder, "*.storm").Single(file => File.ReadLines(file).Any(line => line.StartsWith("grammar ", StringComparison.Ordinal)));
        var header = File.Exists(shared) ? $"grammar {grammar};\n" : "";
        var resolution = new StormImportResolver(path => File.Exists(path) ? header + File.ReadAllText(path) : null).Resolve(root);
        var storm = StormGrammar.Build(resolution);
        var lowering = GrammarIRLowering.Lower(storm);

        Assert.True(resolution.Succeeded && storm.Succeeded && lowering.Succeeded, string.Join("\n", lowering.Diagnostics.Select(diagnostic => diagnostic.Message)));

        var name = Path.GetFileNameWithoutExtension(root);
        var traits = TraitIRBuilder.Build(storm);

        return new EmissionContext(name + ".Generated", name, lowering.Grammar!, MemoizationAnalysisPass.Run(lowering.Grammar!), traits.Traits, traits.RuleTraitBindings, false);
    }

    [Fact]
    [Trait("Tier", "1")]
    public void ThePatternFixtureRecordsTheReferenceTreeOrFailureOfEachPattern()
    {
        var file = Path.Combine(Root, "patterns.txt");
        var recorded = File.ReadAllLines(file).Where(line => line.Length > 0).Select(line => line.Split(' ')[0]);

        Check(file, string.Concat(recorded.Select(pattern => pattern + " " + Outcome(Unescape(pattern[1..])) + "\n")));
    }

    private static string Outcome(string pattern)
    {
        try
        {
            return "tree " + Tree(RegexParser.Parse(pattern));
        }
        catch(FormatException failure)
        {
            return "FormatException " + EmissionSnapshot.Text(failure.Message);
        }
    }

    private static string Tree(ExpressionIR expression)
    {
        return expression switch
        {
            SequenceIR sequence => "seq(" + string.Join(",", sequence.Elements.Select(Tree)) + ")",
            AlternationIR alternation => "alt(" + string.Join(",", alternation.Alternatives.Select(Tree)) + ")",
            OptionalIR optional => "opt(" + Tree(optional.Inner) + ")",
            ZeroOrMoreIR zeroOrMore => "zom(" + Tree(zeroOrMore.Inner) + ")",
            OneOrMoreIR oneOrMore => "oom(" + Tree(oneOrMore.Inner) + ")",
            StringLiteralIR literal => "lit" + EmissionSnapshot.Text(literal.Value),
            CharClassIR charClass => "cls" + EmissionSnapshot.Text(charClass.Text) + "{" + string.Join(";", NfaBuilder.ParseCharClassRanges(charClass.Text).Select(range => (int)range.Lo + "-" + (int)range.Hi)) + "}",
            _ => throw new InvalidOperationException(expression.GetType().Name),
        };
    }

    private static string Unescape(string text)
    {
        var plain = new StringBuilder();
        for(var i = 0; i < text.Length; i++)
        {
            if(text[i] == '\\')
            {
                _ = plain.Append((char)Convert.ToInt32(text.Substring(i + 1, 4), 16));
                i += 4;
            }
            else
            {
                _ = plain.Append(text[i]);
            }
        }

        return plain.ToString();
    }

    private static string Fingerprint(string artifact, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n"));
        return $"{artifact} {bytes.Length} {Convert.ToHexStringLower(SHA256.HashData(bytes))}\n";
    }

    private static void Check(string file, string actual)
    {
        if(Updates)
        {
            File.WriteAllText(file, actual);
        }

        Assert.Equal(File.ReadAllText(file).Replace("\r\n", "\n"), actual);
    }

    private static string RepositoryRoot()
    {
        var folder = AppContext.BaseDirectory;
        while(!File.Exists(Path.Combine(folder, "Storm.slnx")))
        {
            folder = Path.GetDirectoryName(folder)!;
        }

        return folder;
    }
}