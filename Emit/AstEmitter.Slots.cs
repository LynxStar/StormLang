using System.Collections.Generic;
using Storm.SourceGenerator.IR;

namespace Storm.SourceGenerator.Emit;

public static partial class AstEmitter
{
    // Standalone IR test helpers. Generation reads EmissionContext.Nodes throughout.
    internal static IReadOnlyList<NodeSlot> NodeSlots(RuleIR rule, RuleAlternativeIR alternative, string nodeTypeName)
        => new CapturePlan.RuleNodes(rule).Ordinary[alternative].Slots;

    internal static RuleRefIR? RepeatedRuleRef(ExpressionIR inner) => CapturePlan.RepeatedRuleRef(inner);

    internal static List<AnonymousGroupInfo> DetectAnonymousGroups(RuleAlternativeIR alternative)
        => CapturePlan.DetectAnonymousGroups(alternative);
}
