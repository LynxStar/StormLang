using System.Text;
using System.Text.Json;
using Frontend.Reference;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Storm.SourceGenerator.Diagnostics;
using Storm.SourceGenerator.Frontend;

internal class Program
{
    private static void Main(string[] args)
    {
        var root = Path.GetFullPath(args[0]);
        var sources = new List<string>();
        var referenceTests = new[] { "StormLexerTests", "StormParserTests", "StormFrontendDiagnosticLocationPropertyTests", "NamespacedImportParserTests" };
        foreach(var name in referenceTests)
        {
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(root, "Test/Storm.SourceGenerator.Tests/" + name + ".cs")));
            var syntax = tree.GetRoot();
            if(name == "NamespacedImportParserTests")
            {
                foreach(var assignment in syntax.DescendantNodes().OfType<AssignmentExpressionSyntax>())
                {
                    if(constant(assignment.Right) is string source) { sources.Add(source); }
                }
            }
            else
            {
                foreach(var invocation in syntax.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    var called = invocation.Expression.ToString();
                    if(called is "Parse" or "Tokenize" or "ContentTokens")
                    {
                        var argument = invocation.ArgumentList.Arguments[0].Expression;
                        if(constant(argument) is string source) { sources.Add(source); }
                        else if(argument is IdentifierNameSyntax identifier)
                        {
                            var method = invocation.Ancestors().OfType<MethodDeclarationSyntax>().First();
                            foreach(var variable in method.DescendantNodes().OfType<VariableDeclaratorSyntax>())
                            {
                                if(variable.Identifier.Text == identifier.Identifier.Text && variable.Initializer is not null
                                    && constant(variable.Initializer.Value) is string input) { sources.Add(input); }
                            }
                        }
                    }
                    else if(called == "Gen.Elements" && invocation.Ancestors().OfType<MethodDeclarationSyntax>().First().Identifier.Text is
                        "GenUnterminatedStringSource" or "GenUnterminatedCharClassSource" or "GenUnterminatedRegexSource" or "GenIncompleteDeclarationSource")
                    {
                        foreach(var argument in invocation.ArgumentList.Arguments)
                        {
                            if(constant(argument.Expression) is string source) { sources.Add(source); }
                        }
                    }
                }

                foreach(var attribute in syntax.DescendantNodes().OfType<AttributeSyntax>())
                {
                    if(attribute.Name.ToString() == "InlineData" && attribute.ArgumentList is not null
                        && constant(attribute.ArgumentList.Arguments[0].Expression) is string input) { sources.Add(input); }
                }
            }
        }

        sources.AddRange(new[]
        {
    "mode push pop inline default trait => { } , & !",
    "grammar Full;\r\nimport \"common\" as C;\rfragment Digit = [0-9];\ntoken OPEN = \"{\" => push Inner; mode Inner { hidden token SPACE = [ ]+; token CLOSE = \"}\" => pop; } trait Mark : Base = value:Thing? list:Item* more:Item+ one:One; @memo rule R : Mark, Base = &A !B label:C.Name? (A | B)+ as First : Mark, Base | inline Prefix: { label:Wide as W, inline Deeper: { Deep as D, } as N, };",
    "rule R = inline P: {}; rule Next = A;",
    "rule R = inline P: { A, B as Good }; rule Next = A;",
    "rule R = inline P: { label:A as Named, };",
    "rule R = inline P: { inline Q: { A as Deep } as Outer };",
    "rule R = inline ; rule Next = A;",
    "rule R = inline P { A as Named }; rule Next = A;",
    "rule R = inline P: A as Named; rule Next = A;",
    "rule R = inline P: { A as Named;",
    "token A = \"x\" => push; token B = \"y\";",
    "hidden token A = \"x\" => pop;",
    "token A = \"x\" => invalid; token B = \"y\";",
    "mode default { token X = \"x\" => push default; }",
    "mode Inner { rule X = A; }",
    "mode Missing token X = \"x\";",
    "mode Inner { token X = \"x\";",
    "rule Pred = &A? !B+ (C D)*;",
    "token Brackets = []a] [^]x] [\\]];",
    "import \"dir\\\\name\" as Alias; rule Ref = Alias.Name;",
    "\t\r\n// comment\r token A = \"\\n\\r\\t\\\\\\\"\\q\";\n#",
    "\u0085\u00a0\u1680\u2000\u200a\u2028\u2029\u202f\u205f\u3000rule X = A;",
    "token X = `a\\`b`;",
    "import \"x\" as ; rule Next = A;",
    "grammar Test; import foo; rule Next = A;"
});

        var corpus = new List<object>();
        var emitted = new List<string>();
        var fixtures = Path.Combine(root, "Test/Storm.Tests/Frontend/Corpus");
        _ = Directory.CreateDirectory(fixtures);
        foreach(var old in Directory.GetFiles(fixtures, "Cases*.mist"))
        {
            File.Delete(old);
        }

        foreach(var text in sources.Distinct(StringComparer.Ordinal))
        {
            var source = new StormSourceText("test.storm", text);
            var lexerDiagnostics = new List<StormDiagnostic>();
            var tokens = StormLexer.Tokenize(source, lexerDiagnostics);
            var parserDiagnostics = new List<StormDiagnostic>();
            var file = StormParser.Parse(tokens, source, parserDiagnostics);

            var index = corpus.Count;
            var ast = FrontendSnapshot.File(file, true);
            var lex = FrontendSnapshot.Diagnostics(lexerDiagnostics);
            var parse = FrontendSnapshot.Diagnostics(parserDiagnostics);
            corpus.Add(new { source = text, tokens = tokens.Select(t => new { kind = t.Kind.ToString(), t.Lexeme, t.Offset, t.Line, t.Column }), ast, lexerDiagnostics = lex, parserDiagnostics = parse });
            var method = new StringBuilder();
            _ = method.AppendLine($"    public static FrontendCase Case{index}()");
            _ = method.AppendLine("    {");
            _ = method.AppendLine("        var tokens = new List<StormToken>();");
            foreach(var token in tokens)
            {
                _ = method.AppendLine($"        tokens.Add(new StormToken(StormTokenKind.{token.Kind}, {quote(token.Lexeme)}, {token.Offset}, {token.Line}, {token.Column}));");
            }

            _ = method.AppendLine($"        return new FrontendCase({quote(text)}, tokens, {quote(ast)}, {quote(lex)}, {quote(parse)});");
            _ = method.AppendLine("    }");
            emitted.Add(method.ToString());
        }

        for(var start = 0; start < emitted.Count; start += 5)
        {
            var group = start / 5;
            File.WriteAllText(Path.Combine(fixtures, $"Cases{group}.mist"),
                "namespace Storm.Tests.Frontend;\nusing Storm.Frontend;\nusing System.Collections.Generic;\n\npublic static class Cases" + group + "\n{\n" + string.Join("\n", emitted.Skip(start).Take(5)) + "}\n");
        }

        var table = new StringBuilder("namespace Storm.Tests.Frontend;\nusing System.Collections.Generic;\n\npublic static class FrontendCorpus\n{\n    public static List<FrontendCase> All()\n    {\n        var cases = new List<FrontendCase>();\n");
        for(var index = 0; index < emitted.Count; index++)
        {
            _ = table.AppendLine($"        cases.Add(Cases{index / 5}.Case{index}());");
        }

        _ = table.Append("        return cases;\n    }\n}\n");
        File.WriteAllText(Path.Combine(fixtures, "FrontendCorpus.mist"), table.ToString());
        File.WriteAllText(Path.Combine(root, "Test/Fixtures/Frontend/corpus.json"), JsonSerializer.Serialize(corpus, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        Console.WriteLine($"Exported {corpus.Count} reference cases from current C# frontend.");

        static string? constant(ExpressionSyntax expression)
        {
            if(expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression))
            {
                return literal.Token.ValueText;
            }

            if(expression is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.AddExpression)
                && constant(binary.Left) is string left && constant(binary.Right) is string right)
            {
                return left + right;
            }

            return null;
        }

        static string quote(string value)
        {
            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t").Replace("\0", "\\0").Replace("\u0085", "\" + FrontendUnicode.NextLine() + \"").Replace("\u2028", "\" + FrontendUnicode.LineSeparator() + \"").Replace("\u2029", "\" + FrontendUnicode.ParagraphSeparator() + \"") + "\"";
        }
    }
}