using System;
using System.Collections.Generic;
using System.Linq;
using Storm.SourceGenerator.Diagnostics;
using Storm.SourceGenerator.Frontend;
using Storm.SourceGenerator.Resolve;

namespace Storm.SourceGenerator.Validate;

/// <summary>
/// Validates mode-related declarations in the effective grammar.
/// Checks for duplicate mode names, rules inside mode blocks, undefined push targets,
/// pop from default mode, and reserved mode names.
/// </summary>
public static class ModeValidationPass
{
    public static List<StormDiagnostic> Run(StormGrammar grammar)
    {
        var diagnostics = new List<StormDiagnostic>();

        var modeDecls = grammar.Declarations.OfType<StormModeDecl>().ToList();
        var declaredModeNames = new HashSet<string>(grammar.ModeNames, StringComparer.Ordinal);

        ValidateDuplicateModeNames(modeDecls, diagnostics);
        ValidateReservedModeName(modeDecls, diagnostics);
        ValidateRulesInModeBlocks(modeDecls, diagnostics);
        ValidatePushTargets(grammar.Declarations, declaredModeNames, diagnostics);
        ValidatePopFromDefault(grammar, diagnostics);

        return diagnostics;
    }

    /// <summary>
    /// Reports STORM0011 if two mode declarations share the same name.
    /// </summary>
    private static void ValidateDuplicateModeNames(
        List<StormModeDecl> modeDecls,
        List<StormDiagnostic> diagnostics)
    {
        var seen = new Dictionary<string, StormModeDecl>();

        foreach(var modeDecl in modeDecls)
        {
            if(seen.TryGetValue(modeDecl.Name, out var first))
            {
                diagnostics.Add(new StormDiagnostic(
                    StormDiagnosticIds.STORM_DUPLICATE_MODE,
                    StormDiagnosticSeverity.Error,
                    $"Duplicate mode name '{modeDecl.Name}': first declared at {first.Line}:{first.Column}",
                    null,
                    modeDecl.Line,
                    modeDecl.Column));
            }
            else
            {
                seen[modeDecl.Name] = modeDecl;
            }
        }
    }

    /// <summary>
    /// Reports STORM0015 if a mode declaration uses the reserved name "default".
    /// </summary>
    private static void ValidateReservedModeName(
        List<StormModeDecl> modeDecls,
        List<StormDiagnostic> diagnostics)
    {
        foreach(var modeDecl in modeDecls)
        {
            if(modeDecl.Name == "default" || modeDecl.Name.EndsWith(".default", StringComparison.Ordinal))
            {
                diagnostics.Add(new StormDiagnostic(
                    StormDiagnosticIds.STORM_RESERVED_MODE_NAME,
                    StormDiagnosticSeverity.Error,
                    $"'{modeDecl.Name}' is a reserved mode name and cannot be used as a user-defined mode",
                    null,
                    modeDecl.Line,
                    modeDecl.Column));
            }
        }
    }

    /// <summary>
    /// Reports STORM0012 if a mode block contains any rule declarations.
    /// </summary>
    private static void ValidateRulesInModeBlocks(
        List<StormModeDecl> modeDecls,
        List<StormDiagnostic> diagnostics)
    {
        foreach(var modeDecl in modeDecls)
        {
            foreach(var innerDecl in modeDecl.Declarations)
            {
                if(innerDecl is StormRuleDecl)
                {
                    diagnostics.Add(new StormDiagnostic(
                        StormDiagnosticIds.STORM_RULE_IN_MODE,
                        StormDiagnosticSeverity.Error,
                        "Parser rules are not permitted inside mode blocks",
                        null,
                        innerDecl.Line,
                        innerDecl.Column));
                }
            }
        }
    }

    /// <summary>
    /// Reports STORM0013 if a push action references a mode name not in the declared mode set.
    /// </summary>
    private static void ValidatePushTargets(
        IReadOnlyList<StormDeclaration> declarations,
        HashSet<string> declaredModeNames,
        List<StormDiagnostic> diagnostics)
    {
        foreach(var decl in declarations)
        {
            if(GetModeAction(decl) is StormPushAction pushAction && !declaredModeNames.Contains(pushAction.ModeName))
            {
                diagnostics.Add(new StormDiagnostic(
                    StormDiagnosticIds.STORM_UNDEFINED_MODE,
                    StormDiagnosticSeverity.Error,
                    $"Push action references undefined mode '{pushAction.ModeName}'",
                    null,
                    decl.Line,
                    decl.Column));
            }
        }
    }

    /// <summary>
    /// Reports STORM0014 (warning) if a pop action is on a token in the default mode
    /// and no other mode pushes to default. If another mode pushes to default, the pop
    /// is meaningful — it returns the lexer to the mode that pushed.
    /// </summary>
    private static void ValidatePopFromDefault(
        StormGrammar grammar,
        List<StormDiagnostic> diagnostics)
    {
        if(grammar.Declarations.Any(decl =>
            grammar.EnclosingModeOf(decl) != null && GetModeAction(decl) is StormPushAction { ModeName: "default" }))
        {
            return;
        }

        foreach(var decl in grammar.Declarations)
        {
            if(GetModeAction(decl) is StormPopAction && grammar.EnclosingModeOf(decl) == null)
            {
                diagnostics.Add(new StormDiagnostic(
                    StormDiagnosticIds.STORM_POP_FROM_DEFAULT,
                    StormDiagnosticSeverity.Warning,
                    "Pop action on default-mode token has no effect",
                    null,
                    decl.Line,
                    decl.Column));
            }
        }
    }

    /// <summary>
    /// Extracts the mode action from a declaration, if it has one.
    /// </summary>
    private static StormModeAction? GetModeAction(StormDeclaration decl)
    {
        return decl switch
        {
            StormTokenDecl tokenDecl => tokenDecl.Action,
            StormHiddenTokenDecl hiddenTokenDecl => hiddenTokenDecl.Action,
            _ => null,
        };
    }
}
