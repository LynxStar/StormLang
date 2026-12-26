using System.Reflection;
using System.Text;
using System.Text.Json;
using Frontend.Reference;
using Storm.SourceGenerator.Diagnostics;
using Storm.SourceGenerator.Frontend;
using Storm.SourceGenerator.Resolve;

internal static class Capture
{
    internal static string Root = "";
    internal static string Label = "";
    internal static bool IsProperty;
    private sealed record Case(string Kind, string Origin, bool Property, string Code, string Expected);
    private static readonly List<Case> cases = [];
    private static readonly HashSet<string> seen = [];

    internal static void Validation(string kind, StormGrammar grammar, List<StormDiagnostic> diagnostics)
    {
        var names = (Dictionary<string, StormDeclaration>)typeof(StormGrammar).GetField("declarationsByName", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(grammar)!;
        AddValidation(kind, grammar.Declarations, names.Concat(grammar.NamespacedDeclarations).GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => group.First().Value), diagnostics);
    }

    internal static void Left(IReadOnlyList<StormDeclaration> declarations, Func<string, StormDeclaration?> lookup, List<StormDiagnostic> diagnostics)
    {
        var names = new Dictionary<string, StormDeclaration>();
        foreach(var declaration in declarations)
        {
            names[declaration.Name] = declaration;
            walk(declaration.Body);
        }
        AddValidation("LeftRecursionPass", declarations, names, diagnostics);

        void walk(StormExpression expression)
        {
            switch(expression)
            {
                case StormReferenceExpr reference: add(reference.Name); break;
                case StormQualifiedReferenceExpr qualified: add(qualified.Qualifier + "." + qualified.Name); break;
                case StormSequenceExpr sequence: foreach(var element in sequence.Elements) { walk(element); } break;
                case StormAlternationExpr alternation: foreach(var alternative in alternation.Alternatives) { walk(alternative); } break;
                case StormOptionalExpr optional: walk(optional.Inner); break;
                case StormZeroOrMoreExpr zero: walk(zero.Inner); break;
                case StormOneOrMoreExpr one: walk(one.Inner); break;
                case StormPredicateExpr predicate: walk(predicate.Inner); break;
                case StormGroupExpr group: walk(group.Inner); break;
                case StormLabeledExpr labeled: walk(labeled.Element); break;
                case StormNamedAlternative named: walk(named.Expression); break;
                case StormInlineBlockExpr block: walk(block.Prefix); foreach(var arm in block.Arms) { walk(arm.Expression); } break;
            }
        }
        void add(string name) { if(lookup(name) is { } declaration) { names[name] = declaration; } }
    }

    private static void AddValidation(string kind, IReadOnlyList<StormDeclaration> declarations, Dictionary<string, StormDeclaration> names, List<StormDiagnostic> diagnostics)
    {
        var code = new MistCode();
        var decls = MistCode.List("StormDeclaration", declarations.Select(code.Value));
        code.Code.AppendLine("        var names = new Dictionary<string, StormDeclaration>();");
        foreach(var pair in names) { code.Code.AppendLine($"        names[{MistCode.Q(pair.Key)}] = {code.Value(pair.Value)};"); }
        code.Code.AppendLine($"        var grammar = new StormGrammar({decls}, new List<EffectiveDeclaration>(), new Dictionary<string, StormDeclaration>(), names, new List<StormDiagnostic>(), void, new List<string> {{ \"default\" }});");
        Add(kind, code.Code.ToString(), FrontendSnapshot.Diagnostics(diagnostics));
    }

    internal static void Resolution(ImportResolutionResult resolution, StormGrammar grammar)
    {
        if(IsProperty || !(Label.StartsWith("StormGrammarTests.", StringComparison.Ordinal) || Label.StartsWith("NamespacedImportTests.", StringComparison.Ordinal) || Label.StartsWith("ResolutionNamingTests.", StringComparison.Ordinal))) { return; }
        var code = new MistCode();
        code.Code.AppendLine("        var files = new Dictionary<string, StormFile>(System.StringComparer.OrdinalIgnoreCase);");
        code.Code.AppendLine("        var ordered = new List<ResolvedFile>();");
        foreach(var file in resolution.OrderedFiles)
        {
            var value = code.Value(file.Value);
            code.Code.AppendLine($"        files[{MistCode.Q(file.Key)}] = {value};");
            code.Code.AppendLine($"        ordered.Add(new ResolvedFile({MistCode.Q(file.Key)}, {value}));");
        }
        code.Code.AppendLine($"        var resolution = new ImportResolutionResult({MistCode.Q(resolution.RootPath)}, files, ordered, new List<StormDiagnostic>(), true);");
        Add("Resolution", code.Code.ToString(), GrammarSnapshot(grammar));
    }

    internal static void Import(ImportResolutionResult resolution, Dictionary<string, string?> contents)
    {
        if(IsProperty || !Label.StartsWith("StormImportResolverTests.", StringComparison.Ordinal)) { return; }
        var code = new MistCode();
        code.Code.AppendLine("        var contents = new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);");
        foreach(var pair in contents.Where(pair => pair.Value is not null)) { code.Code.AppendLine($"        contents[{MistCode.Q(pair.Key)}] = {MistCode.Q(pair.Value)};"); }
        code.Code.AppendLine($"        var root = {MistCode.Q(resolution.RootPath)};");
        Add("Imports", code.Code.ToString(), ImportSnapshot(resolution));
    }

    private static string GrammarSnapshot(StormGrammar grammar)
    {
        var result = $"{grammar.Succeeded}|{grammar.GrammarName}|" + string.Join(",", grammar.ModeNames) + "\n";
        result += FrontendSnapshot.File(new StormFile(null, [], grammar.Declarations), true) + "\n";
        result += FrontendSnapshot.Diagnostics(grammar.Diagnostics) + "\n";
        foreach(var pair in grammar.NamespacedDeclarations.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            result += pair.Key + "=" + index(pair.Value) + "\n";
        }
        return result;
        int index(StormDeclaration declaration) => grammar.Declarations.Select((candidate, i) => (candidate, i)).First(pair => ReferenceEquals(pair.candidate, declaration)).i;
    }

    private static string ImportSnapshot(ImportResolutionResult resolution)
    {
        var result = $"{resolution.Succeeded}|{resolution.RootPath}\n";
        foreach(var pair in resolution.OrderedFiles) { result += pair.Key + "=" + FrontendSnapshot.File(pair.Value, true) + "\n"; }
        return result + FrontendSnapshot.Diagnostics(resolution.Diagnostics);
    }

    private static void Add(string kind, string code, string expected)
    {
        var key = kind + "\n" + Label + "\n" + code + expected;
        if(seen.Add(key)) { cases.Add(new Case(kind, Label, IsProperty, code, expected)); }
    }

    internal static string Counts() => string.Join(", ", cases.GroupBy(item => item.Kind).Select(group => group.Key + "=" + group.Count()));

    internal static void Write()
    {
        var folder = Path.Combine(Root, "Test/Storm.Tests/Resolution/Corpus");
        Directory.CreateDirectory(folder);
        foreach(var path in Directory.GetFiles(folder, "*.mist")) { File.Delete(path); }
        var grouped = cases.GroupBy(item => (item.Kind, item.Origin)).SelectMany(group => group.Chunk(8).Select(chunk => new { group.Key, Items = chunk })).ToList();
        var factories = new List<string>();
        for(var groupIndex = 0; groupIndex < grouped.Count; groupIndex++)
        {
            var group = grouped[groupIndex];
            var className = "ResolutionCases" + groupIndex;
            var output = new StringBuilder("namespace Storm.Tests.Resolution;\nusing System.Collections.Generic;\nusing Storm.Frontend;\nusing Storm.Diagnostics;\nusing Storm.Resolve;\n\npublic static class " + className + "\n{\n");
            var members = group.Items.ToList();
            output.AppendLine("    public static List<ResolutionCase> All()\n    {\n        var result = new List<ResolutionCase>();");
            for(var i = 0; i < members.Count; i++) { output.AppendLine($"        result.Add(C{i}());"); }
            output.AppendLine("        return result;\n    }");
            for(var i = 0; i < members.Count; i++)
            {
                var item = members[i];
                output.AppendLine($"    private static ResolutionCase C{i}()\n    {{\n{item.Code}");
                var arguments = item.Kind switch
                {
                    "Resolution" => "void, resolution, void, void",
                    "Imports" => "void, void, contents, root",
                    _ => "grammar, void, void, void",
                };
                output.AppendLine($"        return new ResolutionCase({MistCode.Q(item.Kind)}, {MistCode.Q(item.Origin)}, {arguments}, {MistCode.Q(item.Expected)});\n    }}");
            }
            output.AppendLine("}");
            File.WriteAllText(Path.Combine(folder, className + ".mist"), output.ToString());
            factories.Add(className);
        }
        var corpus = new StringBuilder("namespace Storm.Tests.Resolution;\nusing System.Collections.Generic;\n\npublic static class ResolutionCorpus\n{\n    public static List<ResolutionCase> Group(int index)\n    {\n        return index switch\n        {\n");
        for(var i = 0; i < factories.Count; i++) { corpus.AppendLine($"            {i} => {factories[i]}.All(),"); }
        corpus.AppendLine("            _ => new List<ResolutionCase>(),\n        };\n    }\n}");
        File.WriteAllText(Path.Combine(folder, "ResolutionCorpus.mist"), corpus.ToString());
        var tests = new StringBuilder("namespace Storm.Tests.Resolution;\nusing Xunit;\n\npublic class ResolutionParityTests\n{\n");
        foreach(var kind in grouped.Select(group => group.Key.Kind).Distinct())
        {
            var tier = kind switch { "Imports" => 3, "ModeValidationPass" => 1, _ => 2 };
            tests.AppendLine($"    [Theory]\n    [Trait(\"Tier\", \"{tier}\")]");
            for(var i = 0; i < grouped.Count; i++) { if(grouped[i].Key.Kind == kind) { tests.AppendLine($"    [InlineData({i})]"); } }
            tests.AppendLine($"    public void {kind}MatchesCurrentReference(int group)\n    {{\n        foreach(var fixture in ResolutionCorpus.Group(group)) {{ ResolutionAssertions.Check(fixture); }}\n    }}\n");
        }
        tests.AppendLine("}");
        File.WriteAllText(Path.Combine(Root, "Test/Storm.Tests/Resolution/ResolutionParityTests.mist"), tests.ToString());
        File.WriteAllText(Path.Combine(Root, "Test/Fixtures/Resolution/corpus.json"), JsonSerializer.Serialize(cases, new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }
}
