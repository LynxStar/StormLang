using System.Collections;
using System.Reflection;
using Storm.SourceGenerator.Emit;
using Storm.SourceGenerator.IR;

namespace Storm.SourceGenerator.Tests;

public sealed class PairedOutputTests
{
    private static string Fixture(string file)
    {
        return Path.Combine(AppContext.BaseDirectory, "../../../../Fixtures/Parity", file);
    }

    private static EmissionContext Context()
    {
        var lowering = GrammarIRLowering.Lower(ValidationTestHelpers.BuildGrammar(File.ReadAllText(Fixture("Small.storm"))));
        Assert.True(lowering.Succeeded, string.Join("\n", lowering.Diagnostics));
        return new EmissionContext("Pair.Generated", "Small", lowering.Grammar!, emitObsoleteShims: false);
    }

    [Fact]
    [Trait("Tier", "3")]
    public void PlanFollowsLoweredTokenOrderAndSlotOwnership()
    {
        var context = Context();
        var grammar = context.Grammar;
        var leaf = grammar.Rules[0];
        var word = Assert.IsType<TokenRefIR>(Assert.Single(leaf.Alternatives).Expression);
        Assert.Same(grammar.Tokens[1], word.Token);
        var list = Assert.IsType<SequenceIR>(Assert.Single(grammar.Rules[1].Alternatives).Expression);
        Assert.Same(leaf, Assert.IsType<RuleRefIR>(list.Elements[0]).Rule);
        var tail = Assert.IsType<SequenceIR>(Assert.IsType<ZeroOrMoreIR>(list.Elements[1]).Inner);
        Assert.Same(grammar.Tokens[2], Assert.IsType<TokenRefIR>(tail.Elements[0]).Token);
        Assert.Same(leaf, Assert.IsType<RuleRefIR>(tail.Elements[1]).Rule);

        var rows = new List<string> { context.ConsumerNamespace, context.GrammarName };
        foreach(var token in grammar.Tokens.OrderBy(t => t.DeclarationIndex))
        {
            var pattern = token.Expression switch
            {
                StringLiteralIR literal => literal.Value,
                OneOrMoreIR { Inner: CharClassIR chars } => chars.Text + "+",
                _ => throw new InvalidOperationException(),
            };
            rows.AddRange([token.Name, pattern, token.IsHidden ? "hidden" : "default"]);
        }

        foreach(var rule in grammar.Rules)
        {
            var alternative = Assert.Single(rule.Alternatives);
            rows.Add(rule.Name);
            foreach(var slot in AstEmitter.NodeSlots(rule, alternative, rule.Name + "Node"))
            {
                var element = slot.TypeName;
                if(slot.Appends)
                {
                    Assert.StartsWith("ImmutableArray<", element);
                    element = element["ImmutableArray<".Length..^1];
                }

                rows.AddRange([slot.Name, element, slot.Appends ? "append" : "single"]);
            }
        }

        Assert.Equal(File.ReadAllLines(Fixture("plan.txt")), rows);
    }

    [Fact]
    [Trait("Tier", "3")]
    public void ShapeDecisionsFollowLowering()
    {
        const string prefix = """
            token IDENT = [a-z]+;
            token SEMI = ";";
            token COMMA = ",";
            token LP = "(";
            token RP = ")";
            hidden token SP = " ";
            rule Args = IDENT;

            """;
        var rows = new List<string>();
        foreach(var shape in File.ReadAllLines(Fixture("decisions.txt")).Where((_, index) => index % 2 == 0))
        {
            var grammar = ValidationTestHelpers.BuildGrammar(prefix + $"rule Item = name:IDENT {shape};\n");
            var result = GrammarIRLowering.Lower(grammar);
            rows.AddRange([shape, result.Succeeded ? "ok" : string.Join("|", result.Diagnostics.Select(d => $"{d.Id} {d.Severity} {d.Line}:{d.Column} {d.Message}"))]);
        }

        Assert.NotEmpty(rows);
        Assert.Equal(File.ReadAllLines(Fixture("decisions.txt")), rows);
    }

    [Fact]
    [Trait("Tier", "4")]
    public void CompiledOutputAgreesWithSharedObservations()
    {
        var context = Context();
        var assembly = GeneratedParserFidelityTests.CompileContext(context, "PairedOutput");
        var lexer = assembly.GetType("Pair.Generated.SmallLexer")!;
        var parser = assembly.GetType("Pair.Generated.SmallParser")!;
        var kinds = assembly.GetType("Pair.Generated.TokenKind")!;
        var rows = new List<string>();
        foreach(var input in File.ReadAllLines(Fixture("observations.txt")).Where((_, index) => index % 2 == 0))
        {
            var source = Activator.CreateInstance(assembly.GetType("Storm.Runtime.SourceText")!, "input", input)!;
            var bag = Activator.CreateInstance(assembly.GetType("Storm.Runtime.DiagnosticBag")!)!;
            var stream = lexer.GetMethod("Lex")!.Invoke(null, [source, bag])!;
            var node = parser.GetMethod("ParseList")!.Invoke(null, [stream, bag]);
            var trace = "";
            foreach(var token in ((IEnumerable)stream.GetType().GetProperty("AllTokens")!.GetValue(stream)!).Cast<dynamic>())
            {
                trace += $"{Enum.GetName(kinds, token.Kind)}={token.Kind}:{token.Lexeme}@{token.Span.Start}/{token.Span.Length}:{token.Channel}|";
            }

            foreach(var diagnostic in ((IEnumerable)bag.GetType().GetProperty("Entries")!.GetValue(bag)!).Cast<dynamic>())
            {
                trace += $"{diagnostic.FilePath}:{diagnostic.Line}:{diagnostic.Column} {diagnostic.Message}|";
            }

            trace += $"{parser.GetProperty("LastPosition")!.GetValue(null)}/{parser.GetProperty("FarthestPosition")!.GetValue(null)}";
            if(node != null)
            {
                dynamic root = node;
                trace += $" {node.GetType().Name}@{root.Span.Start}/{root.Span.Length}";
                var slots = new List<object> { root.First };
                slots.AddRange(((IEnumerable)root.Elems).Cast<object>());
                Assert.Equal(slots, ((IEnumerable)root.Children()).Cast<object>());
                foreach(var child in slots.Cast<dynamic>())
                {
                    trace += $" {child.GetType().Name}:{child.Name.Lexeme}@{child.Span.Start}/{child.Span.Length}";
                }
            }

            rows.AddRange([input, trace]);
        }

        Assert.NotEmpty(rows);
        Assert.Equal(File.ReadAllLines(Fixture("observations.txt")), rows);
    }

    [Fact]
    [Trait("Tier", "4")]
    public void RuntimeSurfaceAgreesWithSharedMembers()
    {
        var assembly = GeneratedParserFidelityTests.CompileContext(Context(), "PairedRuntimeSurface");
        var rows = new List<string>();
        foreach(var type in assembly.GetTypes().Where(t => t.IsPublic && t.Namespace == "Storm.Runtime").OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            rows.Add($"{type.Name} value={type.IsValueType}");
            var members = new List<string>();
            foreach(var property in type.GetProperties())
            {
                members.Add($"{property.Name}: {property.PropertyType} write={property.CanWrite}");
            }

            foreach(var constructor in type.GetConstructors().Where(c => c.GetParameters().Length > 0))
            {
                members.Add($"new({string.Join(", ", constructor.GetParameters().Select(p => p.ToString()))})");
            }

            foreach(var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => !m.IsSpecialName))
            {
                members.Add(method.ToString()!);
            }

            if(type.IsEnum)
            {
                members.AddRange(Enum.GetNames(type).Select(name => $"{name}={(int)Enum.Parse(type, name)}"));
            }

            members.Sort(StringComparer.Ordinal);
            rows.AddRange(members.Select(member => "  " + member));
        }

        Assert.Equal(File.ReadAllLines(Fixture("runtime-api.txt")), rows);
    }

    [Fact]
    [Trait("Tier", "4")]
    public void RuntimeBehaviorAgreesWithSharedObservations()
    {
        var assembly = GeneratedParserFidelityTests.CompileContext(Context(), "PairedRuntime");
        var lexer = assembly.GetType("Pair.Generated.SmallLexer")!;
        var parser = assembly.GetType("Pair.Generated.SmallParser")!;
        var rows = new List<string>();
        foreach(var input in File.ReadAllLines(Fixture("runtime.txt")).Where((_, index) => index % 2 == 0))
        {
            var text = input.Replace("\\r", "\r").Replace("\\n", "\n").Replace("\\t", "\t");
            var source = Activator.CreateInstance(assembly.GetType("Storm.Runtime.SourceText")!, "input", text)!;
            dynamic bag = Activator.CreateInstance(assembly.GetType("Storm.Runtime.DiagnosticBag")!)!;
            dynamic stream = lexer.GetMethod("Lex")!.Invoke(null, [source, bag])!;
            var node = parser.GetMethod("ParseList")!.Invoke(null, [stream, bag]);
            var trace = "all";
            foreach(var token in stream.AllTokens)
            {
                trace += $" {token.Span.Start}+{token.Span.Length}={token.Span.End}@{token.Start.Line}:{token.Start.Column}-{token.End.Line}:{token.End.Column}";
            }

            trace += " | default";
            foreach(var token in stream.DefaultChannelTokens)
            {
                trace += $" {token.Span.Start}";
            }

            trace += " | errors";
            foreach(var entry in bag.Entries)
            {
                trace += $" {entry.FilePath}:{entry.Line}:{entry.Column}";
            }

            trace += " | cuts";
            foreach(var cut in new[] { -1, (int)bag.Count + 1, (int)bag.Count, 1, 0 })
            {
                bag.TruncateTo(cut);
                trace += $" {bag.Count}/{bag.Messages.Count}/{bag.HasErrors}";
            }

            trace += " | tree";
            if(node != null)
            {
                dynamic root = node;
                root.SetParentLinks();
                trace += $" {node.GetType().Name}@{root.Span.Start}+{root.Span.Length} root={root.Parent == null}";
                foreach(var child in root.Children())
                {
                    trace += $" {child.GetType().Name}@{child.Span.Start}+{child.Span.Length} linked={ReferenceEquals(child.Parent, node)}";
                }
            }

            rows.AddRange([input, trace]);
        }

        Assert.NotEmpty(rows);
        Assert.Equal(File.ReadAllLines(Fixture("runtime.txt")), rows);
    }
}