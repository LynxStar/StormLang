using System.Collections.Generic;
using Storm.SourceGenerator.Frontend;
using Storm.SourceGenerator.IR;

namespace Storm.SourceGenerator.Emit;

internal enum CaptureKind
{
    Token,
    Rule,
    Group,
}

// Preserve grammar identity for trait checks even where two captures share C# storage.
internal readonly record struct CaptureType(CaptureKind Kind, string? Symbol, StormFieldCardinality Cardinality)
{
    internal static CaptureType For(TraitFieldIR field)
    {
        return new(field.IsToken ? CaptureKind.Token : CaptureKind.Rule, field.TypeName, field.Cardinality);
    }

    internal static CaptureType For(ExpressionIR? source, StormFieldCardinality cardinality)
    {
        return source switch
        {
            RuleRefIR rule => new(CaptureKind.Rule, rule.Rule.Name, cardinality),
            TokenRefIR token => new(CaptureKind.Token, token.Token.Name, cardinality),
            _ => new(CaptureKind.Token, null, cardinality),
        };
    }

    internal bool IsList => Cardinality is StormFieldCardinality.ZeroOrMore or StormFieldCardinality.OneOrMore;
    internal bool IsNullable => Cardinality == StormFieldCardinality.Optional;

    internal CaptureType Storage => new(Kind, Kind == CaptureKind.Token ? null : Symbol,
        IsList ? StormFieldCardinality.ZeroOrMore : Cardinality);

    internal string ElementName => Kind switch
    {
        CaptureKind.Rule => EmittedNames.BaseNode(Symbol!),
        CaptureKind.Group => Symbol!,
        _ => "Token",
    };

    internal string Render()
    {
        return IsList ? $"ImmutableArray<{ElementName}>" : ElementName + (IsNullable ? "?" : "");
    }
}

// A row owns the public properties. A group owns its fields. Both lists are in child
// order. A forwarding property receives the same source as its owner but yields no child.
internal sealed record Capture(string Name, CaptureType Type, ExpressionIR? Source, string? Label = null,
    bool IsChild = true, bool MayBeAbsent = false, CaptureGroup? Group = null)
{
    internal bool IsNodeType => Type.Kind == CaptureKind.Rule;
    internal bool IsNullable => Type.IsNullable;
    internal bool IsList => Type.IsList;

    internal string DefaultValue => IsList ? $" = {Type.Render()}.Empty;"
        : IsNullable ? "" : IsNodeType ? " = default!;" : " = default;";
}

internal sealed record CaptureGroup(string StructName, int Index, IReadOnlyList<Capture> Fields);