using System;
using System.Collections.Generic;
using System.Linq;

namespace Storm.SourceGenerator.Emit;

public static partial class AstEmitter
{
    private static void EmitAlternativeChildren(CodeWriter writer, List<CapturePlan.NodeShape> shapes)
    {
        writer.WriteBlock("public override IEnumerable<SyntaxNode> Children()", () => writer.WriteBlock("switch (__StormAlternative)", () =>
            {
                foreach(var shape in shapes)
                {
                    writer.WriteLine($"case {shape.Discriminator}:");
                    writer.Indent();
                    foreach(var property in shape.Properties.Where(property => property.IsChild))
                    {
                        _ = EmitYields(writer, property.Name, property, 0, false);
                    }

                    writer.WriteLine("yield break;");
                    writer.Dedent();
                }
            }));
    }

    private static void EmitChildrenOverride(CodeWriter writer, List<Capture> properties)
    {
        writer.WriteBlock("public override IEnumerable<SyntaxNode> Children()", () =>
        {
            var yields = false;
            foreach(var property in properties.Where(property => property.IsChild))
            {
                yields |= EmitYields(writer, property.Name, property, 0, false);
            }

            if(!yields)
            {
                writer.WriteLine("yield break;");
            }
        });
    }

    private static bool EmitYields(CodeWriter writer, string access, Capture capture, int depth, bool inStruct)
    {
        var mayBeNull = capture.IsNullable || capture.MayBeAbsent;
        if(capture.Group is { } group)
        {
            if(!HoldsNodes(group))
            {
                return false;
            }

            if(capture.IsList)
            {
                var item = depth == 0 ? "groupItem" : "groupItem" + depth;
                EmitLoop(writer, access, item, inStruct, () => EmitFieldYields(writer, item, group, depth + 1));
            }
            else if(mayBeNull)
            {
                writer.WriteBlock($"if ({access} != null)", () => EmitFieldYields(writer, access + ".Value", group, depth));
            }
            else
            {
                EmitFieldYields(writer, access, group, depth);
            }

            return true;
        }

        if(!capture.IsNodeType)
        {
            return false;
        }

        if(capture.IsList)
        {
            EmitLoop(writer, access, "child", inStruct, () => writer.WriteLine("yield return child;"));
        }
        else if(mayBeNull)
        {
            writer.WriteBlock($"if ({access} != null)", () => writer.WriteLine($"yield return {access};"));
        }
        else
        {
            writer.WriteLine($"yield return {access};");
        }

        return true;
    }

    private static void EmitFieldYields(CodeWriter writer, string item, CaptureGroup group, int depth)
    {
        foreach(var field in group.Fields)
        {
            _ = EmitYields(writer, item + "." + field.Name, field, depth, true);
        }
    }

    // A node's list property starts empty, but a group struct's list field has no initializer: a struct built without it
    // holds a default array, which cannot be enumerated.
    private static void EmitLoop(CodeWriter writer, string access, string item, bool inStruct, Action body)
    {
        if(inStruct)
        {
            writer.WriteBlock($"if (!{access}.IsDefault)", () => writer.WriteBlock($"foreach (var {item} in {access})", body));
        }
        else
        {
            writer.WriteBlock($"foreach (var {item} in {access})", body);
        }
    }

    private static bool HoldsNodes(CaptureGroup group)
    {
        return group.Fields.Any(field => field.IsNodeType || (field.Group != null && HoldsNodes(field.Group)));
    }
}