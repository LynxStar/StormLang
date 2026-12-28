using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Storm.SourceGenerator.Generator;

namespace Storm.SourceGenerator.Tests;

[Trait("Tier", "4")]
public sealed class InlineChoiceTests
{
    private const string Tokens = """
        grammar Test;
        token X="x"; token A="a"; token B="b";
        rule P=X;
        """;

    [Fact]
    public void UnknownTailsStayInOrderAndRetryFromTheEndOfTheSharedPrefix()
    {
        var parser = Compile(Tokens + """

            rule Y=A;
            rule Long=P A B; rule Short=P Y;
            rule R=inline P: { long:Long as Big, short:Short as Small };
            rule Earlier=inline P: { short:Short as Small, long:Long as Big };
            rule Same=P; rule Direct=P A;
            rule Middle=inline P: { Long as Big, inline Same: { Short as Small } as Nested, Direct as Last };
            rule Empty=P;
            rule Last=inline P: { Long as Big, Empty as Fallback };
            """);

        var small = Parse(parser, "R", "xa", "SmallRNode", 2, 2);
        var target = Property(small, "Short");
        Assert.Equal("ShortNode", target.GetType().Name);
        Assert.Equal("PNode", Property(target, "P").GetType().Name);
        Assert.Equal("YNode", Property(target, "Y").GetType().Name);
        _ = Parse(parser, "R", "xab", "BigRNode", 3, 3);
        _ = Parse(parser, "Earlier", "xab", "SmallEarlierNode", 2, 2);
        _ = Parse(parser, "Middle", "xa", "SmallMiddleNode", 2, 2);
        _ = Parse(parser, "Last", "xa", "FallbackLastNode", 1, 2);
        _ = Parse(parser, "Last", "x", "FallbackLastNode", 1, 1);
    }

    [Fact]
    public void AnUnnamedSiblingOfAnInlineBlockConstructsTheDeclaredDefaultSubtype()
    {
        var parser = Compile(Tokens + """

            rule Long=P A; rule R=inline P: { Long as Big } | B;
            """);

        var big = Parse(parser, "R", "xa", "BigRNode", 2, 2);
        Assert.Equal("LongNode", Property(big, "Long").GetType().Name);
        var other = Parse(parser, "R", "b", "DefaultRNode", 1, 1);
        Assert.Equal("b", Property(Property(other, "B"), "Lexeme"));
        Assert.Equal(big.GetType().BaseType, other.GetType().BaseType);
    }

    [Fact]
    public void ProjectingANamedPrefixConstructsItsConcreteType()
    {
        var parser = Compile(Tokens + """

            rule R=inline Named: { item:Target as Wrapped } | B;
            rule Named=(X A) as Pair;
            rule Target=head:Named B;
            """);

        var result = Parse(parser, "R", "xab", "WrappedRNode", 3, 3);
        var prefix = Property(Property(result, "Item"), "Head");
        Assert.Equal("PairNamedNode", prefix.GetType().Name);
        Assert.Equal("x", Property(Property(prefix, "X"), "Lexeme"));
        Assert.Equal("a", Property(Property(prefix, "A"), "Lexeme"));
    }

    private static object Property(object node, string name)
    {
        return node.GetType().GetProperty(name)!.GetValue(node)!;
    }

    private static object Parse(Assembly parser, string rule, string input, string expected, int end, int farthest)
    {
        var source = Activator.CreateInstance(parser.GetType("Storm.Runtime.SourceText")!, "test.storm", input)!;
        var diagnostics = Activator.CreateInstance(parser.GetType("Storm.Runtime.DiagnosticBag")!)!;
        var tokens = parser.GetType("Test.Generated.TestLexer")!.GetMethod("Lex")!.Invoke(null, [source, diagnostics]);
        var (node, position, reached) = GeneratedRule.ParseWithPositions(parser, rule, tokens!, diagnostics);

        Assert.Equal(0, Property(diagnostics, "Count"));
        Assert.Equal((expected, end, farthest), (node?.GetType().Name, position, reached));
        return node!;
    }

    private static Assembly Compile(string grammar)
    {
        var references = new[] { "System.Runtime", "System.Collections", "System.Collections.Immutable", "System.Linq", "System.Text.RegularExpressions" }
            .Select(name => (MetadataReference)MetadataReference.CreateFromFile(Assembly.Load(name).Location))
            .Append(MetadataReference.CreateFromFile(typeof(object).Assembly.Location))
            .Append(MetadataReference.CreateFromFile(typeof(ImmutableArray).Assembly.Location));
        var compilation = CSharpCompilation.Create("InlineChoice", [], references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        _ = CSharpGeneratorDriver.Create(new StormIncrementalGenerator())
            .AddAdditionalTexts([new GrammarFile(grammar)])
            .RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics);

        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error || diagnostic.Id == "CS8785");
        using var stream = new MemoryStream();
        var emitted = generated.Emit(stream);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(10)));
        return Assembly.Load(stream.ToArray());
    }

    private sealed class GrammarFile(string text) : AdditionalText
    {
        public override string Path => "Test.storm";

        public override SourceText GetText(CancellationToken cancellationToken = default)
        {
            return SourceText.From(text);
        }
    }
}
