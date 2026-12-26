using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using Storm.SourceGenerator.Analyze;
using Storm.SourceGenerator.Emit;
using Storm.SourceGenerator.IR;
using Storm.SourceGenerator.Resolve;

namespace Storm.SourceGenerator.Tests;

/// <summary>
/// Records the reflected members and behavior of the compiled reference nodes. The Mist suite reads the same lines from
/// the nodes its own renderer writes, so the two files mirror each other. STORM_UPDATE_EMIT_FIXTURES=1 rewrites them.
/// </summary>
public sealed class PairedAstTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "../../../../Fixtures");

    public static TheoryData<string> Grammars => [.. Directory.GetFiles(Path.Combine(Fixtures, "Ast"), "*.txt").Select(file => Path.GetFileNameWithoutExtension(file)).Order(StringComparer.Ordinal)];

    [Theory]
    [Trait("Tier", "4")]
    [MemberData(nameof(Grammars))]
    public void CompiledNodesHaveTheSharedMembersAndChildren(string grammar)
    {
        var assembly = GeneratedParserFidelityTests.CompileSources([AstEmitter.EmitRuntimeTypes(), AstEmitter.EmitAstNodes(Context(grammar))], "PairedAst" + grammar);
        var file = Path.Combine(Fixtures, "Ast", grammar + ".txt");
        var actual = string.Concat(new AstObserver(assembly, grammar + ".Generated").Rows().Select(row => row + "\n"));
        if(Environment.GetEnvironmentVariable("STORM_UPDATE_EMIT_FIXTURES") == "1")
        {
            File.WriteAllText(file, actual);
        }

        Assert.NotEmpty(actual);
        Assert.Equal(File.ReadAllText(file).Replace("\r\n", "\n"), actual);
    }

    private static EmissionContext Context(string grammar)
    {
        var folder = Path.Combine(Fixtures, "Emit", "Grammars", grammar);
        var resolution = new StormImportResolver(path => File.Exists(path) ? File.ReadAllText(path) : null).Resolve(Path.Combine(folder, grammar + ".storm"));
        var storm = StormGrammar.Build(resolution);
        var lowering = GrammarIRLowering.Lower(storm);
        Assert.True(resolution.Succeeded && storm.Succeeded && lowering.Succeeded);
        var traits = TraitIRBuilder.Build(storm);
        return new EmissionContext(grammar + ".Generated", grammar, lowering.Grammar!, MemoizationAnalysisPass.Run(lowering.Grammar!), traits.Traits, traits.RuleTraitBindings, emitObsoleteShims: true);
    }
}

internal sealed class AstObserver
{
    private readonly Assembly assembly;
    private readonly string space;
    private readonly List<Type> types;
    private readonly Dictionary<object, string> labels = new(ReferenceEqualityComparer.Instance);

    public AstObserver(Assembly assembly, string space)
    {
        this.assembly = assembly;
        this.space = space;
        types = [.. assembly.GetTypes()
            .Where(type => (type.IsPublic || type.IsNestedPublic) && type.Namespace == space && (type.IsInterface || type.IsSubclassOf(Runtime("SyntaxNode")) || (type.IsValueType && !type.IsEnum)))
            .OrderBy(type => type.FullName, StringComparer.Ordinal)];
    }

    public List<string> Rows()
    {
        var rows = new List<string>();
        foreach(var type in types)
        {
            var bases = new List<string>();
            if(type.BaseType != null && !type.IsValueType)
            {
                bases.Add(Name(type.BaseType));
            }

            bases.AddRange(type.GetInterfaces().Select(Name).Order(StringComparer.Ordinal));
            rows.Add($"{Kind(type)} {Name(type)}{(bases.Count == 0 ? "" : " : ")}{string.Join(", ", bases)}");
            if(type.IsValueType)
            {
                rows.AddRange(type.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(field => $"  {field.Name}: {Name(field.FieldType)}"));
            }
            else
            {
                foreach(var property in Declared(type))
                {
                    rows.Add($"  {property.Name}: {Name(property.PropertyType)} write={property.CanWrite}{Obsolete(property)}");
                }

                if(type.IsSealed)
                {
                    Behavior(type, rows);
                }
            }
        }

        return rows;
    }

    private void Behavior(Type type, List<string> rows)
    {
        var constructor = Assert.Single(type.GetConstructors());
        var fresh = constructor.Invoke(new object?[constructor.GetParameters().Length]);
        rows.AddRange(Declared(type).Where(property => Describe(property.GetValue(fresh)) != "-").Select(property => $"  fresh {property.Name} = {Describe(property.GetValue(fresh))}"));

        var full = RuntimeHelpers.GetUninitializedObject(type);
        var hollow = RuntimeHelpers.GetUninitializedObject(type);
        foreach(var property in Declared(type).Where(property => property.CanWrite))
        {
            property.SetValue(full, Value(property.PropertyType, property.Name));
            property.SetValue(hollow, Hollow(property.PropertyType));
        }

        rows.AddRange(Declared(type).Where(property => !property.CanWrite).Select(property => $"  read {property.Name} = {Describe(property.GetValue(full))}"));
        foreach(var contract in type.GetInterfaces().OrderBy(contract => contract.Name, StringComparer.Ordinal))
        {
            rows.AddRange(Declared(contract).Select(property => $"  read {contract.Name}.{property.Name} = {Describe(property.GetValue(full))}"));
        }

        var alternative = type.GetProperty("__StormAlternative", BindingFlags.NonPublic | BindingFlags.Instance);
        for(var i = 0; i < (alternative == null ? 1 : 16); i++)
        {
            alternative?.SetValue(full, i);
            alternative?.SetValue(hollow, i);
            var children = Children(full);
            Assert.Equal(children.Count, children.Distinct().Count());
            Assert.Empty(Children(hollow));
            if(children.Count > 0)
            {
                rows.Add($"  children {i} = {string.Join(" ", children)}");
            }
        }
    }

    private List<string> Children(object node)
    {
        return [.. ((IEnumerable)node.GetType().GetMethod("Children")!.Invoke(node, null)!).Cast<object?>().Where(child => child != null).Select(child => labels[child!])];
    }

    private object Value(Type type, string path)
    {
        if(type.IsGenericType)
        {
            var element = type.GetGenericArguments()[0];
            return type.Name.StartsWith("Nullable", StringComparison.Ordinal)
                ? Value(element, path)
                : Items(element, [Value(element, path + "[0]"), Value(element, path + "[1]")]);
        }

        if(type == Runtime("Token"))
        {
            var span = Activator.CreateInstance(Runtime("SourceSpan"), 0, 1);
            var position = Activator.CreateInstance(Runtime("LinePosition"), 1, 1);
            return Activator.CreateInstance(type, 1, span, position, position, Enum.ToObject(Runtime("TokenChannel"), 0), path)!;
        }

        var value = RuntimeHelpers.GetUninitializedObject(types.Find(candidate => candidate.BaseType == type) ?? type);
        if(type.IsValueType)
        {
            foreach(var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                field.SetValue(value, Value(field.FieldType, path + "." + field.Name));
            }
        }
        else
        {
            labels[value] = path;
        }

        return value;
    }

    private static object? Hollow(Type type)
    {
        if(!type.IsGenericType)
        {
            return type.IsValueType ? RuntimeHelpers.GetUninitializedObject(type) : null;
        }

        var element = type.GetGenericArguments()[0];
        var hollow = Hollow(element);
        return type.Name.StartsWith("Nullable", StringComparison.Ordinal) ? hollow : Items(element, hollow == null ? [] : [hollow]);
    }

    private static object Items(Type element, object[] values)
    {
        var items = Array.CreateInstance(element, values.Length);
        for(var i = 0; i < values.Length; i++)
        {
            items.SetValue(values[i], i);
        }

        return typeof(ImmutableArray).GetMethods()
            .Single(method => method.Name == "Create" && method.GetParameters().Length == 1 && method.GetParameters()[0].ParameterType.IsArray)
            .MakeGenericMethod(element).Invoke(null, [items])!;
    }

    private string Describe(object? value)
    {
        if(value == null)
        {
            return "-";
        }

        var type = value.GetType();
        if(type == Runtime("Token"))
        {
            var lexeme = (string?)type.GetProperty("Lexeme")!.GetValue(value);
            return string.IsNullOrEmpty(lexeme) ? "-" : lexeme;
        }

        if(type.IsGenericType)
        {
            if((bool)type.GetProperty("IsDefault")!.GetValue(value)!)
            {
                return "-";
            }

            var items = ((IEnumerable)value).Cast<object?>().Select(Describe).ToList();
            return items.Count == 0 ? "-" : string.Join(",", items);
        }

        return labels.TryGetValue(value, out var label) ? label : Name(type);
    }

    private static List<PropertyInfo> Declared(Type type)
    {
        return [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)];
    }

    private static string Obsolete(PropertyInfo property)
    {
        return property.GetCustomAttribute<ObsoleteAttribute>() is { } obsolete ? $" obsolete={obsolete.Message}" : "";
    }

    private static string Kind(Type type)
    {
        return type.IsInterface ? "trait" : type.IsValueType ? "group" : type.IsSealed ? "node" : "base";
    }

    private string Name(Type type)
    {
        if(type.IsGenericType)
        {
            var element = Name(type.GetGenericArguments()[0]);
            return type.Name.StartsWith("Nullable", StringComparison.Ordinal) ? element + "?" : "[" + element + "]";
        }

        var name = type.FullName!;
        return type.Namespace == space ? name[(space.Length + 1)..] : name[(name.LastIndexOf('.') + 1)..];
    }

    private Type Runtime(string name)
    {
        return assembly.GetType("Storm.Runtime." + name)!;
    }
}