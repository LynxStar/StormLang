namespace Storm.SourceGenerator.Tests;

public sealed class PairedLexerTests
{
    [Theory]
    [Trait("Tier", "4")]
    [InlineData("Modes")]
    [InlineData("Mist")]
    [InlineData("Unicode")]
    [InlineData("Literals")]
    public void CompiledLexerAgreesWithSharedObservations(string grammar)
    {
        var context = EmissionFixtureTests.Production(grammar);
        var assembly = GeneratedParserFidelityTests.CompileContext(context, "Paired" + grammar);
        var lexer = assembly.GetType($"{context.ConsumerNamespace}.{grammar}Lexer")!;
        var kinds = assembly.GetType($"{context.ConsumerNamespace}.TokenKind")!;
        var file = Path.Combine(AppContext.BaseDirectory, "../../../../Fixtures/Parity", grammar + ".lexer.txt");
        var rows = new List<string>();
        foreach(var input in File.ReadAllLines(file).Where((_, index) => index % 2 == 0))
        {
            var text = input.Replace("\\r", "\r").Replace("\\n", "\n").Replace("\\t", "\t").Replace("\\0", "\0");
            var source = Activator.CreateInstance(assembly.GetType("Storm.Runtime.SourceText")!, "input", text)!;
            dynamic bag = Activator.CreateInstance(assembly.GetType("Storm.Runtime.DiagnosticBag")!)!;
            dynamic stream = lexer.GetMethod("Lex")!.Invoke(null, [source, bag])!;
            var trace = "";
            foreach(var token in stream.AllTokens)
            {
                int kind = token.Kind;
                var mode = kind < context.Grammar.Tokens.Count ? lexer.GetMethod("GetTokenMode")!.Invoke(null, [kind]) : -1;
                trace += $"{Enum.GetName(kinds, kind)}={kind}/{mode}:{token.Lexeme}@{token.Span.Start}+{token.Span.Length}:{token.Start.Line}:{token.Start.Column}-{token.End.Line}:{token.End.Column}:{token.Channel}|";
            }

            foreach(var entry in bag.Entries)
            {
                trace += $"{entry.FilePath}:{entry.Line}:{entry.Column} {entry.Message}|";
            }

            rows.AddRange([input, trace.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t").Replace("\0", "\\0")]);
        }

        Assert.NotEmpty(rows);
        Assert.Equal(File.ReadAllLines(file), rows);
    }
}