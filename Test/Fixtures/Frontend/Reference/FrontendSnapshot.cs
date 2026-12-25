using Storm.SourceGenerator.Diagnostics;
using Storm.SourceGenerator.Frontend;

namespace Frontend.Reference;

public static class FrontendSnapshot
{
    private static string Q(string value)
    {
        return $"{value.Length}:{value}";
    }

    private static string Names(IReadOnlyList<string>? values)
    {
        if(values is IReadOnlyList<string> names)
        {
            var result = "[";
            foreach(var name in names) { result += Q(name); }

            return result + "]";
        }

        return "void";
    }

    private static string Position(int offset, int line, int column, bool locations)
    {
        if(locations) { return $"@{offset},{line},{column}"; }

        return "";
    }

    public static string File(StormFile file, bool locations)
    {
        var result = "File(";
        if(file.GrammarDeclaration is StormGrammarDecl grammar)
        {
            result = result + Q(grammar.Name) + Position(grammar.Offset, grammar.Line, grammar.Column, locations);
        }
        else { result += "void"; }

        foreach(var import in file.Imports)
        {
            result = result + "Import(" + Q(import.Path);
            if(import.Alias is string alias) { result += Q(alias); }
            else { result += "void"; }

            result = result + Position(import.Offset, import.Line, import.Column, locations) + ")";
        }

        foreach(var declaration in file.Declarations) { result += Declaration(declaration, locations); }

        return result + ")";
    }

    private static string Declaration(StormDeclaration declaration, bool locations)
    {
        var value = Q(declaration.Name) + Position(declaration.Offset, declaration.Line, declaration.Column, locations);
        if(declaration is StormModeDecl mode)
        {
            foreach(var member in mode.Declarations) { value += Declaration(member, locations); }

            return "Mode(" + value + ")";
        }

        if(declaration is StormTraitDecl traitDecl)
        {
            value += Names(traitDecl.ComposedTraits);
            foreach(var member in traitDecl.Fields)
            {
                value = value + Q(member.FieldName) + Q(member.TypeName) + $"{member.Cardinality}";
            }

            return "Trait(" + value + ")";
        }

        value += Expression(declaration.Body, locations);
        if(declaration is StormRuleDecl rule)
        {
            return "Rule(" + value + $"{rule.IsMemo}" + Names(rule.TraitBindings) + ")";
        }

        if(declaration is StormTokenDecl token) { return "Token(" + value + Action(token.Action) + ")"; }

        if(declaration is StormHiddenTokenDecl hidden) { return "Hidden(" + value + Action(hidden.Action) + ")"; }

        return "Fragment(" + value + ")";
    }

    private static string Action(StormModeAction? action)
    {
        if(action is StormPushAction push) { return "Push(" + Q(push.ModeName) + ")"; }

        if(action is StormPopAction) { return "Pop"; }

        return "void";
    }

    public static string Expression(StormExpression expression, bool locations)
    {
        if(expression is StormSequenceExpr sequence)
        {
            var value = "Sequence(";
            foreach(var item in sequence.Elements) { value += Expression(item, locations); }

            return value + ")";
        }

        if(expression is StormAlternationExpr alternation)
        {
            var value = "Alternation(";
            foreach(var item in alternation.Alternatives) { value += Expression(item, locations); }

            return value + ")";
        }

        if(expression is StormOptionalExpr optional) { return "Optional(" + Expression(optional.Inner, locations) + ")"; }

        if(expression is StormZeroOrMoreExpr zero) { return "Zero(" + Expression(zero.Inner, locations) + ")"; }

        if(expression is StormOneOrMoreExpr one) { return "One(" + Expression(one.Inner, locations) + ")"; }

        if(expression is StormGroupExpr group) { return "Group(" + Expression(group.Inner, locations) + ")"; }

        if(expression is StormPredicateExpr predicate) { return $"Predicate({predicate.IsNegated}" + Expression(predicate.Inner, locations) + ")"; }

        if(expression is StormStringLiteralExpr literal) { return "String(" + Q(literal.Value) + ")"; }

        if(expression is StormCharClassExpr charClass) { return "Class(" + Q(charClass.Text) + ")"; }

        if(expression is StormRegexLiteralExpr regexExpr) { return "Regex(" + Q(regexExpr.Pattern) + ")"; }

        if(expression is StormReferenceExpr reference) { return "Reference(" + Q(reference.Name) + ")"; }

        if(expression is StormQualifiedReferenceExpr qualified) { return "Qualified(" + Q(qualified.Qualifier) + Q(qualified.Name) + ")"; }

        if(expression is StormLabeledExpr labeled) { return "Label(" + Q(labeled.Label) + Expression(labeled.Element, locations) + ")"; }

        if(expression is StormNamedAlternative named) { return "Named(" + Q(named.AlternativeName) + Names(named.TraitBindings) + Expression(named.Expression, locations) + ")"; }

        if(expression is StormInlineBlockExpr block)
        {
            var value = "Inline(" + Position(block.Offset, block.Line, block.Column, locations) + Expression(block.Prefix, locations);
            foreach(var arm in block.Arms)
            {
                value += Q(arm.AlternativeName);
                if(arm.Label is string label) { value += Q(label); }
                else { value += "void"; }

                value += Expression(arm.Expression, locations);
            }

            return value + ")";
        }

        return "Unknown";
    }

    public static string Diagnostics(IReadOnlyList<StormDiagnostic> diagnostics)
    {
        var result = "";
        foreach(var diagnostic in diagnostics)
        {
            result = result + Q(diagnostic.Id) + $"{diagnostic.Severity}" + Q(diagnostic.Message);
            if(diagnostic.FilePath is string path) { result += Q(path); }
            else { result += "void"; }

            result += $"@{diagnostic.Line},{diagnostic.Column}";
        }

        return result;
    }
}