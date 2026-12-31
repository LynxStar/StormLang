using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Storm.SourceGenerator.Emit;
using Storm.SourceGenerator.IR;
using Storm.SourceGenerator.Resolve;

namespace Storm.SourceGenerator.Tests;

/// <summary>
/// Unit tests for trait interface emission and node class implements lists.
/// Validates: Requirements 6.1, 6.2, 7.1, 7.2
/// </summary>
public class TraitEmitterTests
{
    // ═══════════════════════════════════════════════════════════════════
    //  Helpers
    // ═══════════════════════════════════════════════════════════════════

    private static Func<string, string?> InMemoryFileReader(Dictionary<string, string> files)
    {
        return path =>
        {
            var normalized = StormImportResolver.CanonicalizePath(path);
            if(files.TryGetValue(normalized, out var contents))
            {
                return contents;
            }

            return null;
        };
    }

    /// <summary>
    /// Creates an EmissionContext with full trait IR building.
    /// Runs the complete pipeline: parse → lower → build trait IR → create context.
    /// </summary>
    private static EmissionContext CreateContextWithTraits(string grammar, string grammarName = "Test", string ns = "Test.Generated")
    {
        var files = new Dictionary<string, string>
        {
            ["root/main.storm"] = "grammar " + grammarName + ";\n" + grammar
        };

        var resolver = new StormImportResolver(InMemoryFileReader(files));
        var resolution = resolver.Resolve("root/main.storm");
        var stormGrammar = StormGrammar.Build(resolution);
        var loweringResult = GrammarIRLowering.Lower(stormGrammar);

        Assert.True(loweringResult.Succeeded, "Grammar lowering failed: " +
            string.Join(", ", loweringResult.Diagnostics.Select(d => d.Message)));
        Assert.NotNull(loweringResult.Grammar);

        var traitResult = TraitIRBuilder.Build(stormGrammar);

        return new EmissionContext(
            ns, grammarName, loweringResult.Grammar!,
            traits: traitResult.Traits,
            ruleTraitBindings: traitResult.RuleTraitBindings);
    }

    private static InterfaceDeclarationSyntax GetInterfaceDeclaration(EmissionContext ctx, string interfaceName)
    {
        var root = CSharpSyntaxTree.ParseText(AstEmitter.EmitAstNodes(ctx)).GetRoot();
        var declaration = Assert.Single(root.DescendantNodes().OfType<InterfaceDeclarationSyntax>(),
            candidate => candidate.Identifier.ValueText == interfaceName);
        Assert.Contains(declaration.Modifiers, modifier => modifier.IsKind(SyntaxKind.PublicKeyword));
        return declaration;
    }

    private static void AssertGetter(InterfaceDeclarationSyntax declaration, string propertyName, string expectedType)
    {
        var property = Assert.Single(declaration.Members.OfType<PropertyDeclarationSyntax>(),
            member => member.Identifier.ValueText == propertyName);
        Assert.Equal(expectedType, property.Type.ToString());

        var accessorList = Assert.IsType<AccessorListSyntax>(property.AccessorList);
        var accessor = Assert.Single(accessorList.Accessors);
        Assert.Equal(SyntaxKind.GetAccessorDeclaration, accessor.Kind());
    }

    // ═══════════════════════════════════════════════════════════════════
    //  Simple trait → interface declaration
    // ═══════════════════════════════════════════════════════════════════

    [Fact]
    public void SimpleTrait_EmitsInterfaceWithCorrectName()
    {
        var ctx = CreateContextWithTraits(
            "token Ident = [a-z]+;\nrule Expr = Ident;\ntrait Callable = body:Expr;");

        var output = AstEmitter.EmitAstNodes(ctx);

        Assert.Contains("public interface ICallableNode", output);
    }

    [Fact]
    public void SimpleTrait_EmitsPropertyWithRuleNodeType()
    {
        var ctx = CreateContextWithTraits(
            "token Ident = [a-z]+;\nrule Expr = Ident;\ntrait Callable = body:Expr;");

        var output = AstEmitter.EmitAstNodes(ctx);

        Assert.Contains("ExprNode Body { get; }", output);
    }

    // ═══════════════════════════════════════════════════════════════════
    //  Token field type
    // ═══════════════════════════════════════════════════════════════════

    [Fact]
    public void TraitWithTokenField_EmitsTokenPropertyType()
    {
        var ctx = CreateContextWithTraits(
            "token Ident = [a-z]+;\ntrait Named = name:Ident;");

        var output = AstEmitter.EmitAstNodes(ctx);

        Assert.Contains("public interface INamedNode", output);
        Assert.Contains("Token Name { get; }", output);
    }

    // ═══════════════════════════════════════════════════════════════════
    //  Rule field type
    // ═══════════════════════════════════════════════════════════════════

    [Fact]
    public void TraitWithRuleField_EmitsRuleNodePropertyType()
    {
        var ctx = CreateContextWithTraits(
            "token Num = [0-9]+;\nrule Body = Num;\ntrait HasBody = body:Body;");

        AssertGetter(GetInterfaceDeclaration(ctx, "IHasBodyNode"), "Body", "BodyNode");
    }

    // ═══════════════════════════════════════════════════════════════════
    //  Optional cardinality (?)
    // ═══════════════════════════════════════════════════════════════════

    [Fact]
    public void TraitWithOptionalTokenField_EmitsNullableTokenType()
    {
        var ctx = CreateContextWithTraits(
            "token Semi = \";\";\ntrait MaybeSemi = semi:Semi?;");

        var output = AstEmitter.EmitAstNodes(ctx);

        Assert.Contains("Token? Semi { get; }", output);
    }

    [Fact]
    public void TraitWithOptionalRuleField_EmitsNullableNodeType()
    {
        var ctx = CreateContextWithTraits(
            "token Num = [0-9]+;\nrule Body = Num;\ntrait Opt = body:Body?;");

        AssertGetter(GetInterfaceDeclaration(ctx, "IOptNode"), "Body", "BodyNode?");
    }

    // ═══════════════════════════════════════════════════════════════════
    //  Zero-or-more cardinality (*)
    // ═══════════════════════════════════════════════════════════════════

    [Fact]
    public void TraitWithZeroOrMoreTokenField_EmitsImmutableArrayToken()
    {
        var ctx = CreateContextWithTraits(
            "token Comma = \",\";\ntrait Many = items:Comma*;");

        var output = AstEmitter.EmitAstNodes(ctx);

        Assert.Contains("ImmutableArray<Token> Items { get; }", output);
    }

    [Fact]
    public void TraitWithZeroOrMoreRuleField_EmitsImmutableArrayNode()
    {
        var ctx = CreateContextWithTraits(
            "token Num = [0-9]+;\nrule Stmt = Num;\ntrait Block = stmts:Stmt*;");

        AssertGetter(GetInterfaceDeclaration(ctx, "IBlockNode"), "Stmts", "ImmutableArray<StmtNode>");
    }

    // ═══════════════════════════════════════════════════════════════════
    //  One-or-more cardinality (+)
    // ═══════════════════════════════════════════════════════════════════

    [Fact]
    public void TraitWithOneOrMoreTokenField_EmitsImmutableArrayToken()
    {
        var ctx = CreateContextWithTraits(
            "token Comma = \",\";\ntrait AtLeastOne = items:Comma+;");

        var output = AstEmitter.EmitAstNodes(ctx);

        Assert.Contains("ImmutableArray<Token> Items { get; }", output);
    }

    [Fact]
    public void TraitWithOneOrMoreRuleField_EmitsImmutableArrayNode()
    {
        var ctx = CreateContextWithTraits(
            "token Num = [0-9]+;\nrule Stmt = Num;\ntrait AtLeastOne = stmts:Stmt+;");

        var output = AstEmitter.EmitAstNodes(ctx);

        Assert.Contains("ImmutableArray<StmtNode> Stmts { get; }", output);
    }

    // ═══════════════════════════════════════════════════════════════════
    //  Trait composition → interface inheritance
    // ═══════════════════════════════════════════════════════════════════

    [Fact]
    public void TraitComposition_EmitsInterfaceWithBaseInterface()
    {
        var ctx = CreateContextWithTraits(
            "token Ident = [a-z]+;\nrule Body = Ident;\ntrait Base = name:Ident;\ntrait Extended : Base = body:Body;");

        var output = AstEmitter.EmitAstNodes(ctx);

        Assert.Contains("public interface IBaseNode", output);
        Assert.Contains("public interface IExtendedNode : IBaseNode", output);
    }

    [Fact]
    public void TraitComposition_WithoutOwnFields_EmitsPublicInterface()
    {
        var ctx = CreateContextWithTraits("""
            token WORD = [a-z]+;
            trait Named = name:WORD;
            trait Tagged = tag:WORD;
            trait Entry : Named, Tagged;
            """);

        var entry = GetInterfaceDeclaration(ctx, "IEntryNode");
        Assert.Empty(entry.Members);
    }

    [Fact]
    public void TraitComposition_ExtendedInterfaceOnlyEmitsOwnProperties()
    {
        var ctx = CreateContextWithTraits("""
            token Ident = [a-z]+;
            rule Body = Ident;
            rule WithClause = Ident;
            rule WhereClause = Ident;
            trait Base = name:Ident;
            trait Extended : Base = body:Body withClauses:WithClause* constraints:WhereClause*;
            """);

        var extended = GetInterfaceDeclaration(ctx, "IExtendedNode");
        var baseList = Assert.IsType<BaseListSyntax>(extended.BaseList);
        Assert.Equal("IBaseNode", Assert.Single(baseList.Types).Type.ToString());
        AssertGetter(extended, "Body", "BodyNode");
        AssertGetter(extended, "WithClauses", "ImmutableArray<WithClauseNode>");
        AssertGetter(extended, "Constraints", "ImmutableArray<WhereClauseNode>");
        Assert.DoesNotContain(extended.Members.OfType<PropertyDeclarationSyntax>(),
            property => property.Identifier.ValueText == "Name");
    }

    // ═══════════════════════════════════════════════════════════════════
    //  Rule binding trait → sealed class implements interface
    // ═══════════════════════════════════════════════════════════════════

    [Fact]
    public void RuleBindingTrait_SealedClassImplementsInterface()
    {
        var ctx = CreateContextWithTraits(
            "token Ident = [a-z]+;\ntrait Named = name:Ident;\nrule Foo : Named = name:Ident;");

        var output = AstEmitter.EmitAstNodes(ctx);

        Assert.Contains("public sealed class FooNode : SyntaxNode, INamedNode", output);
    }

    // ═══════════════════════════════════════════════════════════════════
    //  Rule binding multiple traits → class implements all interfaces
    // ═══════════════════════════════════════════════════════════════════

    [Fact]
    public void RuleBindingMultipleTraits_ImplementsAllInterfaces()
    {
        var ctx = CreateContextWithTraits(
            "token Ident = [a-z]+;\ntoken Num = [0-9]+;\ntrait Named = name:Ident;\ntrait Valued = value:Num;\nrule Item : Named, Valued = name:Ident value:Num;");

        var output = AstEmitter.EmitAstNodes(ctx);

        Assert.Contains("public sealed class ItemNode : SyntaxNode, INamedNode, IValuedNode", output);
    }
}