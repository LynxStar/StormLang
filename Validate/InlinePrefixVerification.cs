using System.Collections.Generic;
using System.Linq;
using Storm.SourceGenerator.Diagnostics;
using Storm.SourceGenerator.Resolve;

namespace Storm.SourceGenerator.Validate;

public static class InlinePrefixVerification
{
    public static List<StormDiagnostic> Verify(StormGrammar grammar)
    {
        return grammar.InlineBlocks.Diagnostics.ToList();
    }
}
