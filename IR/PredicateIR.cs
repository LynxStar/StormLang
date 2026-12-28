using System.Collections.Generic;

namespace Storm.SourceGenerator.IR;

/// <summary>A lookahead that consumes no tokens and captures no AST children.</summary>
public abstract class PredicateIR : ExpressionIR
{
    public bool IsNegated { get; }

    private protected PredicateIR(bool isNegated)
    {
        IsNegated = isNegated;
    }
}

public sealed class RulePredicateIR : PredicateIR
{
    public RuleIR Rule { get; }

    internal RulePredicateIR(RuleIR rule, bool isNegated) : base(isNegated)
    {
        Rule = rule;
    }
}

public sealed class TokenPredicateIR : PredicateIR
{
    public TokenTestIR Test { get; }

    internal TokenPredicateIR(TokenTestIR test, bool isNegated) : base(isNegated)
    {
        Test = test;
    }
}

/// <summary>A fixed-width test of visible tokens, with offsets relative to the parser cursor.</summary>
public abstract record TokenTestIR;

public sealed record TokenMatchIR(int Offset, TokenIR Token, string? Text) : TokenTestIR;

public sealed record TokenSequenceTestIR(IReadOnlyList<TokenTestIR> Tests) : TokenTestIR;

public sealed record TokenChoiceTestIR(IReadOnlyList<TokenTestIR> Tests) : TokenTestIR;
