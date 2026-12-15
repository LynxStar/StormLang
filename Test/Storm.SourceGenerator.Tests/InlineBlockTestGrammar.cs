using Storm.SourceGenerator.Frontend;
using Storm.SourceGenerator.Resolve;

namespace Storm.SourceGenerator.Tests;

internal static class InlineBlockTestGrammar
{
    internal const int RuleLine = 10;
    internal const int RuleColumn = 3;
    internal const int BlockColumn = 17;

    internal static StormGrammar Build(StormExpression expression)
    {
        var file = new StormFile(new StormGrammarDecl("Test", 0, 1, 1), [],
        [
            new StormTokenDecl("X", new StormStringLiteralExpr("x"), 0, 2, 1),
            new StormTokenDecl("Y", new StormStringLiteralExpr("y"), 0, 3, 1),
            new StormFragmentDecl("F", new StormStringLiteralExpr("x"), 0, 4, 1),
            new StormRuleDecl("P", new StormReferenceExpr("X"), 0, 5, 1),
            new StormRuleDecl("Arm", new StormSequenceExpr([new StormReferenceExpr("P"), new StormReferenceExpr("Y")]), 0, 6, 1),
            new StormRuleDecl("LiteralPrefix", new StormStringLiteralExpr("x"), 0, 7, 1),
            new StormRuleDecl("LiteralArm", new StormSequenceExpr([new StormStringLiteralExpr("x"), new StormReferenceExpr("Y")]), 0, 8, 1),
            new StormRuleDecl("Different", new StormReferenceExpr("Y"), 0, 9, 1),
            new StormRuleDecl("Start", new StormAlternationExpr([expression, new StormReferenceExpr("X")]), 0, RuleLine, RuleColumn),
        ]);
        return StormGrammar.Build(new ImportResolutionResult(
            "root", new Dictionary<string, StormFile> { ["root"] = file }, [new("root", file)], [], true));
    }

    internal static StormInlineBlockExpr Block(string prefix, StormExpression arm, int column = BlockColumn)
    {
        return new StormInlineBlockExpr(new StormReferenceExpr(prefix), [new StormInlineArm(arm, "Armed", null)], 0, RuleLine, column);
    }
}