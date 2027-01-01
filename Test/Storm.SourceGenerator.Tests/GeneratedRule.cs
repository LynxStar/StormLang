using System.Reflection;
using System.Runtime.CompilerServices;

namespace Storm.SourceGenerator.Tests;

internal static class GeneratedRule
{
    public static (object? Node, int EndPosition, int FarthestPosition) ParseWithPositions(
        Assembly assembly, string rule, object tokens, object diagnostics)
    {
        return ParseWithPositions(assembly.GetType("Test.Generated.TestParser")!, rule, tokens, diagnostics);
    }

    public static (object? Node, int EndPosition, int FarthestPosition) ParseWithPositions(
        Type generated, string rule, object tokens, object diagnostics)
    {
        var parser = generated.GetNestedType("WithPositions")!;
        var result = Assert.IsAssignableFrom<ITuple>(parser.GetMethod("Parse" + rule)!.Invoke(null, [tokens, diagnostics]));
        Assert.Equal(3, result.Length);
        return (result[0], (int)result[1]!, (int)result[2]!);
    }
}