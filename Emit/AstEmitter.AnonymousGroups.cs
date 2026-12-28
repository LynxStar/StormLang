using System.Collections.Generic;
using System.Linq;
using Storm.SourceGenerator.IR;
using Cardinality = Storm.SourceGenerator.Frontend.StormFieldCardinality;

namespace Storm.SourceGenerator.Emit;

public static partial class AstEmitter
{
    private sealed record ObsoleteShim(string GroupPropertyName, string PropertyName, string TypeName, string Body);

    // Migration shims are optional views over the final group fields. They never
    // participate in trait satisfaction or own children.
    private static List<ObsoleteShim> BuildGroupShims(List<Capture> properties)
    {
        var shims = new List<ObsoleteShim>();
        var used = new HashSet<string>(properties.Select(property => property.Name));
        foreach(var property in properties)
        {
            if(property.Group is not { } group)
            {
                continue;
            }

            var names = new HashSet<string>();
            foreach(var field in group.Fields)
            {
                var access = property.Name;
                if(field.Label != null)
                {
                    var name = CapturePlan.EnsureUnique(field.Name, names);
                    if(used.Add(name))
                    {
                        var type = field.Type;
                        var fallback = field.IsNodeType && !field.IsNullable && !field.IsList ? "default!" : "default";
                        var body = $"{access}.{field.Name}";
                        if(property.IsList)
                        {
                            body = $"{access}.Length > 0 ? {access}[^1].{field.Name} : {fallback}";
                        }
                        else if(property.IsNullable)
                        {
                            body = $"{access}?.{field.Name}";
                            if(type.Kind == CaptureKind.Token && type.Cardinality == Cardinality.One)
                            {
                                type = type with { Cardinality = Cardinality.Optional };
                            }
                            else
                            {
                                body += " ?? " + fallback;
                            }
                        }

                        shims.Add(new ObsoleteShim(access, name, type.Render(), body));
                    }
                }

                if(property.IsList && field.Source is RuleRefIR rule && !field.IsList && !field.IsNullable)
                {
                    var name = CapturePlan.EnsureUnique(CapturePlan.PascalCase(rule.Rule.Name) + "s", names);
                    if(used.Add(name))
                    {
                        var type = field.Type with { Cardinality = property.Type.Cardinality };
                        shims.Add(new ObsoleteShim(access, name, type.Render(),
                            $"{access}.Select(g => g.{field.Name}).ToImmutableArray()"));
                    }
                }
            }
        }

        return shims;
    }

    private static void EmitGroupStruct(CodeWriter writer, CaptureGroup model)
    {
        writer.WriteBlock($"public struct {model.StructName}", () =>
        {
            foreach(var field in model.Fields)
            {
                writer.WriteLine($"public {field.Type.Render()} {field.Name};");
            }

            foreach(var nested in model.Fields.Select(field => field.Group).OfType<CaptureGroup>())
            {
                writer.WriteEmptyLine();
                EmitGroupStruct(writer, nested);
            }
        });
    }
}