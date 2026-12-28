using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Storm.SourceGenerator.Generator;

namespace Storm.SourceGenerator.Tests;

[Trait("Tier", "4")]
public sealed class NamespacedImportParserTests
{
    private static readonly Dictionary<string, string> Files = new()
    {
        ["root/main.storm"] =
            "grammar Test;\n" +
            "import \"tokens.storm\";\n" +
            "import \"lib.storm\" as L;\n" +
            "import \"lib.storm\" as M;\n" +
            "import \"outer.storm\" as O;\n" +
            "rule Foo = A;\n" +
            "rule L_Foo = B;\n" +
            "rule Start = L.Bar Foo;\n" +
            "rule Twice = first:L.Foo second:M.Foo;\n" +
            "rule Deep = O.Wrap;\n" +
            "rule Picked = L.Pick;\n" +
            "rule Marking = L.Mark;\n" +
            "rule Blocked = L.Block;\n",
        ["root/tokens.storm"] = "token A = \"a\";\ntoken B = \"b\";\ntoken C = \"c\";\nhidden token WS = [ ]+;\n",
        ["root/lib.storm"] =
            "import \"tokens.storm\";\n" +
            "@memo\nrule Foo = B C?;\n" +
            "rule Bar = Foo;\n" +
            "rule Head = B;\n" +
            "rule Wide = Head C;\n" +
            "rule Narrow = Head A;\n" +
            "rule Pick = inline Head: { Wide as WideArm, Narrow as NarrowArm };\n" +
            "trait Marked = mark:B;\n" +
            "rule Mark : Marked = mark:B;\n" +
            "token OPEN = \"{\" => push Inner;\n" +
            "mode Inner {\n    token WORD = [a-z]+;\n    token CLOSE = \"}\" => pop;\n}\n" +
            "rule Block = OPEN WORD CLOSE;\n",
        ["root/outer.storm"] = "import \"inner/inner.storm\" as I;\nrule Wrap = I.Leaf;\n",
        ["root/inner/inner.storm"] = "import \"../tokens.storm\";\nrule Leaf = Foo;\nrule Foo = C;\n",
    };

    private static readonly Lazy<Assembly> Parser = new(() => Compile(Files));

    [Theory]
    [InlineData("Start", "b c a", "StartNode", 3)]
    [InlineData("Start", "a a", null, 0)]
    [InlineData("L_Foo", "b", "L_FooNode", 1)]
    [InlineData("L_Foo2", "b c", "L_Foo2Node", 2)]
    [InlineData("Twice", "b b c", "TwiceNode", 3)]
    [InlineData("Deep", "c", "DeepNode", 1)]
    [InlineData("Picked", "b a", "PickedNode", 2)]
    [InlineData("Marking", "b", "MarkingNode", 1)]
    [InlineData("Blocked", "{abc}", "BlockedNode", 3)]
    public void AnImportedRuleParsesThroughTheRulesItsOwnFileNames(string rule, string input, string? node, int consumed)
    {
        var source = Activator.CreateInstance(Parser.Value.GetType("Storm.Runtime.SourceText")!, "test.storm", input)!;
        var diagnostics = Activator.CreateInstance(Parser.Value.GetType("Storm.Runtime.DiagnosticBag")!)!;
        var tokens = Parser.Value.GetType("Test.Generated.TestLexer")!.GetMethod("Lex")!.Invoke(null, [source, diagnostics]);
        var (parsed, position, _) = GeneratedRule.ParseWithPositions(Parser.Value, rule, tokens!, diagnostics);

        Assert.Equal((node, consumed), (parsed?.GetType().Name, position));
    }

    [Fact]
    public void EachRuleHasOneEntryPoint_TheRootsUnderTheirOwnNames()
    {
        var entries = Parser.Value.GetType("Test.Generated.TestParser")!.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.Name.StartsWith("Parse", StringComparison.Ordinal))
            .Select(method => method.Name + ":" + method.ReturnType.Name);

        Assert.Equal(
            [
                "ParseFoo:FooNode", "ParseL_Foo:L_FooNode", "ParseStart:StartNode", "ParseTwice:TwiceNode", "ParseDeep:DeepNode",
                "ParsePicked:PickedNode", "ParseMarking:MarkingNode", "ParseBlocked:BlockedNode", "ParseL_Foo2:L_Foo2Node",
                "ParseL_Bar:L_BarNode", "ParseL_Head:L_HeadNode", "ParseL_Wide:L_WideNode", "ParseL_Narrow:L_NarrowNode",
                "ParseL_Pick:L_PickNode", "ParseL_Mark:L_MarkNode", "ParseL_Block:L_BlockNode", "ParseO_Wrap:O_WrapNode",
                "ParseO_I_Leaf:O_I_LeafNode", "ParseO_I_Foo:O_I_FooNode",
            ],
            entries);
        Assert.Contains(Parser.Value.GetType("Test.Generated.L_MarkNode")!.GetInterfaces(), type => type.Name == "IL_MarkedNode");
    }

    [Fact]
    public void TokenKindNamesReserveTheEmittedNamesOfNamespacedTokens()
    {
        var assembly = Compile(new Dictionary<string, string>
        {
            ["root/main.storm"] = "grammar Test; import \"operators.storm\" as _; import \"other.storm\" as value; rule R=_.SYNTH_PLUS \"+\" value._;",
            ["root/operators.storm"] = "token SYNTH_PLUS=\"other\";",
            ["root/other.storm"] = "token _=\"end\";",
        });

        var kindType = assembly.GetType("Test.Generated.TokenKind")!;
        Assert.Equal(["__SYNTH_PLUS", "value__2", "__SYNTH_PLUS_2", "EndOfFile", "Error"], Enum.GetNames(kindType));
    }

    [Fact]
    public void DeclarationFileMembershipSurvivesRenumberingTheTokenKinds()
    {
        const string keywords = "import \"keywords/tokens.storm\";\n";
        const string operators = "import \"operators/tokens.storm\";\n";
        var files = new Dictionary<string, string>
        {
            ["root/main.storm"] = "grammar Test;\n" + keywords + operators +
                "import \"../shared/library.storm\" as Lib;\n" +
                "token ROOT = \"root\";\nrule Start = KEY PLUS Lib.OPEN ROOT \"!\";\n",
            ["root/keywords/tokens.storm"] = "token KEY = \"key\";\nhidden token WS = [ ]+;",
            ["root/operators/tokens.storm"] = "token PLUS = \"+\";",
            ["shared/library.storm"] = "token OPEN = \"{\" => push Inner;\nmode Inner { token CLOSE = \"}\" => pop; }",
        };
        var first = Compile(files);
        files["root/main.storm"] = files["root/main.storm"].Replace(keywords + operators, operators + keywords, StringComparison.Ordinal);
        var second = Compile(files);

        var declarationFiles = new Dictionary<string, string?>
        {
            ["KEY"] = "keywords/tokens.storm",
            ["WS"] = "keywords/tokens.storm",
            ["PLUS"] = "operators/tokens.storm",
            ["ROOT"] = "main.storm",
            ["Lib_OPEN"] = "../shared/library.storm",
            ["Lib_CLOSE"] = "../shared/library.storm",
            ["EndOfFile"] = null,
            ["Error"] = null,
        };
        var queryPaths = declarationFiles.Values.OfType<string>().Distinct().Concat(["tokens.storm", "missing.storm", null]);
        foreach(var assembly in new[] { first, second })
        {
            var kindType = assembly.GetType("Test.Generated.TokenKind")!;
            var query = assembly.GetType("Test.Generated.TestLexer")!.GetMethod("IsDeclaredIn")!;
            var syntheticName = Assert.Single(Enum.GetNames(kindType), name => name.StartsWith("__SYNTH_", StringComparison.Ordinal));
            foreach(var (name, declaredIn) in declarationFiles.Append(new(syntheticName, null)))
            {
                var kind = Enum.Parse(kindType, name);
                foreach(var file in queryPaths)
                {
                    Assert.Equal(file != null && file == declaredIn, query.Invoke(null, [kind, file]));
                }
            }

            Assert.Equal(true, query.Invoke(null, [Enum.Parse(kindType, "KEY"), "KEYWORDS/TOKENS.STORM"]));
            Assert.Equal(false, query.Invoke(null, [Enum.ToObject(kindType, int.MaxValue), "main.storm"]));
        }

        foreach(var name in new[] { "KEY", "PLUS" })
        {
            Assert.NotEqual(
                (int)Enum.Parse(first.GetType("Test.Generated.TokenKind")!, name),
                (int)Enum.Parse(second.GetType("Test.Generated.TokenKind")!, name));
        }
    }

    private static Assembly Compile(Dictionary<string, string> files)
    {
        var references = new[] { "System.Runtime", "System.Collections", "System.Collections.Immutable", "System.Linq", "System.Text.RegularExpressions" }
            .Select(name => (MetadataReference)MetadataReference.CreateFromFile(Assembly.Load(name).Location))
            .Append(MetadataReference.CreateFromFile(typeof(object).Assembly.Location))
            .Append(MetadataReference.CreateFromFile(typeof(ImmutableArray).Assembly.Location));
        var compilation = CSharpCompilation.Create("NamespacedImportParser", [], references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        _ = CSharpGeneratorDriver.Create(new StormIncrementalGenerator())
            .AddAdditionalTexts([.. files.Select(file => (AdditionalText)new GrammarFile(file.Key, file.Value))])
            .RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var generatorDiagnostics);

        Assert.Empty(generatorDiagnostics);

        using var stream = new MemoryStream();
        var emitted = generated.Emit(stream);

        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(10)));

        return Assembly.Load(stream.ToArray());
    }

    private sealed class GrammarFile(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default)
        {
            return SourceText.From(text);
        }
    }
}
