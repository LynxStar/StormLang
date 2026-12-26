using System.Collections;
using System.Reflection;
using FsCheck;
using FsCheck.Xunit;
using Xunit;

internal static class Program
{
    private static void Main(string[] args)
    {
        Capture.Root = args[0];
        var assembly = Assembly.GetExecutingAssembly();
        var count = 0;
        foreach(var type in assembly.GetTypes().Where(type => type.Namespace == "Storm.SourceGenerator.Tests" && type.IsPublic).OrderBy(type => type.Name))
        {
            foreach(var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).OrderBy(method => method.Name))
            {
                var inputs = new List<object?[]>();
                var property = method.GetCustomAttribute<PropertyAttribute>();
                if(property is null && method.GetCustomAttribute<FactAttribute>() is { } fact && fact is not TheoryAttribute) { inputs.Add([]); }
                foreach(var data in method.GetCustomAttributes<InlineDataAttribute>()) { inputs.Add(data.GetData(method).Single()); }
                foreach(var member in method.GetCustomAttributes<MemberDataAttribute>()) { inputs.AddRange(member.GetData(method)); }
                if(property is not null) { inputs.Add([]); }
                for(var i = 0; i < inputs.Count; i++)
                {
                    Capture.Label = type.Name + "." + method.Name + "[" + i + "]";
                    Capture.IsProperty = property is not null;
                    try
                    {
                        var arguments = inputs[i];
                        var parameters = method.GetParameters();
                        if(parameters.Length > 0 && parameters[^1].IsDefined(typeof(ParamArrayAttribute)))
                        {
                            var fixedCount = parameters.Length - 1;
                            var packed = Array.CreateInstance(parameters[^1].ParameterType.GetElementType()!, arguments.Length - fixedCount);
                            for(var j = fixedCount; j < arguments.Length; j++) { packed.SetValue(arguments[j], j - fixedCount); }
                            arguments = arguments.Take(fixedCount).Append(packed).ToArray();
                        }
                        var result = method.Invoke(Activator.CreateInstance(type), arguments);
                        if(result is Property checkedProperty)
                        {
                            var config = Config.QuickThrowOnFailure.WithMaxTest(24).WithQuietOnSuccess(true);
                            var replay = typeof(Replay).GetConstructors().Single().Invoke([new Rnd(1065UL), null]);
                            config = config.WithReplay(Microsoft.FSharp.Core.FSharpOption<Replay>.Some((Replay)replay));
                            Check.One(config, checkedProperty);
                        }
                        count++;
                    }
                    catch(Exception exception) { throw new InvalidOperationException(Capture.Label, exception is TargetInvocationException invocation ? invocation.InnerException : exception); }
                }
            }
        }
        Capture.Write();
        Console.WriteLine($"Captured {count} reference cases; {Capture.Counts()}");
    }
}
