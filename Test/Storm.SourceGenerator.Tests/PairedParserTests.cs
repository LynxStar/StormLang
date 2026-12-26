using System.Text;
using Storm.SourceGenerator.Emit;
using Storm.SourceGenerator.IR;

namespace Storm.SourceGenerator.Tests;

public sealed class PairedParserTests
{
    [Theory]
    [Trait("Tier", "4")]
    [InlineData("Mist")]
    [InlineData("Shapes")]
    [InlineData("Predicates")]
    [InlineData("Literals")]
    public void GeneratedParserMatchesSharedTraces(string grammar)
    {
        var context = EmissionFixtureTests.Production(grammar);
        var assembly = GeneratedParserFidelityTests.CompileContext(context, "PairedParser" + grammar);
        var lexer = assembly.GetType($"{context.ConsumerNamespace}.{grammar}Lexer")!;
        var parser = assembly.GetType($"{context.ConsumerNamespace}.{grammar}Parser")!;
        var file = Path.Combine(AppContext.BaseDirectory, "../../../../Fixtures/Parity", grammar + ".parser.txt");
        var rows = new List<string>();
        foreach(var input in File.ReadAllLines(file).Where((_, index) => index % 2 == 0))
        {
            var parts = input.Split('|', 2);
            var text = parts[1].Replace("\\n", "\n").Replace("\\s", " ").Replace("\\r", "\r");
            var source = Activator.CreateInstance(assembly.GetType("Storm.Runtime.SourceText")!, "input", text)!;
            dynamic bag = Activator.CreateInstance(assembly.GetType("Storm.Runtime.DiagnosticBag")!)!;
            bag.Add("seed", "prior", 2, 3);
            var stream = lexer.GetMethod("Lex")!.Invoke(null, [source, bag])!;
            var result = parser.GetMethod("Parse" + parts[0])!.Invoke(null, [stream, bag]);
            var trace = new StringBuilder();
            _ = trace.Append($"{parser.GetProperty("LastPosition")!.GetValue(null)}/{parser.GetProperty("FarthestPosition")!.GetValue(null)}");
            foreach(var entry in bag.Entries)
            {
                _ = trace.Append($"|{entry.FilePath}:{entry.Line}:{entry.Column} {entry.Message}");
            }

            if(result != null)
            {
                Tree(trace, result);
            }

            rows.Add(input);
            rows.Add(trace.Replace("\n", "\\n").Replace("\r", "\\r").ToString());
        }

        Assert.NotEmpty(rows);
        if(Environment.GetEnvironmentVariable("STORM_UPDATE_EMIT_FIXTURES") == "1")
        {
            File.WriteAllLines(file, rows);
        }

        Assert.Equal(File.ReadAllLines(file), rows);
    }

    [Theory]
    [Trait("Tier", "4")]
    [InlineData("Item", "a;;", "a", ";;", 3)]
    [InlineData("Item", "a", "a", "", 1)]
    [InlineData("Turned", ";;a", "a", ";;", 3)]
    [InlineData("Lists", ",,;", ",,", ";", 3)]
    [InlineData("Pick", "a;;", "a", ";;", 3)]
    public void CapturesNamedLikeAListBuilderKeepTheirTokens(string rule, string input, string first, string repeated, int consumed)
    {
        var file = Path.Combine(AppContext.BaseDirectory, "../../../../Fixtures/Parity/Clash.storm");
        var lowering = GrammarIRLowering.Lower(ValidationTestHelpers.BuildGrammar(File.ReadAllText(file)));
        Assert.True(lowering.Succeeded, string.Join("\n", lowering.Diagnostics));
        var assembly = GeneratedParserFidelityTests.CompileContext(new EmissionContext("Clash.Generated", "Clash", lowering.Grammar!), "PairedParserClash");
        var source = Activator.CreateInstance(assembly.GetType("Storm.Runtime.SourceText")!, "clash", input)!;
        dynamic bag = Activator.CreateInstance(assembly.GetType("Storm.Runtime.DiagnosticBag")!)!;
        var stream = assembly.GetType("Clash.Generated.ClashLexer")!.GetMethod("Lex")!.Invoke(null, [source, bag])!;
        var parser = assembly.GetType("Clash.Generated.ClashParser")!;
        dynamic node = parser.GetMethod("Parse" + rule)!.Invoke(null, [stream, bag])!;
        if(rule == "Pick")
        {
            node = node.Tail;
        }

        Assert.Equal(first, Text(node.MarksBuilder));
        Assert.Equal(repeated, Text(node.Marks));
        Assert.Equal(0, bag.Count);
        Assert.Equal(consumed, parser.GetProperty("LastPosition")!.GetValue(null));
        Assert.Equal(consumed, parser.GetProperty("FarthestPosition")!.GetValue(null));
    }

    private static string Text(dynamic captured)
    {
        return captured is System.Collections.IEnumerable tokens
            ? string.Concat(tokens.Cast<dynamic>().Select(token => (string)token.Lexeme))
            : captured.Lexeme;
    }

    private static void Tree(StringBuilder trace, dynamic node)
    {
        Assert.Null((object?)node.Origin);
        _ = trace.Append($"({node.GetType().Name}@{node.Span.Start}+{node.Span.Length}");
        Hidden(trace, node.LeadingHiddenTokens);
        Hidden(trace, node.TrailingHiddenTokens);
        foreach(var child in node.Children())
        {
            Tree(trace, child);
        }

        _ = trace.Append(')');
    }

    private static void Hidden(StringBuilder trace, dynamic tokens)
    {
        _ = trace.Append('|');
        foreach(var token in tokens)
        {
            _ = trace.Append($"{token.Kind}@{token.Span.Start}+{token.Span.Length},");
        }
    }
}