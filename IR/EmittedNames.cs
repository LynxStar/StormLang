using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using Storm.SourceGenerator.Diagnostics;
using Storm.SourceGenerator.Frontend;
using Storm.SourceGenerator.Resolve;

namespace Storm.SourceGenerator.IR;

/// <summary>
/// The identifier each declaration is generated under. A root name is kept, so the root grammar's generated API never
/// moves. A qualified name cannot be a parser method, node type or token kind as written, so its parts are joined by
/// underscores and numbered past any identifier already taken, or any type an identifier already taken generates.
/// The token kind scope also reserves the enum's built-ins before allocating synthetic names.
/// </summary>
internal sealed class EmittedNames
{
    internal const string EndOfFileKind = "EndOfFile";
    internal const string ErrorKind = "Error";

    // C# reserves value__ for the enum's underlying storage.
    private readonly HashSet<string> tokenKinds = new(StringComparer.Ordinal) { EndOfFileKind, ErrorKind, "value__" };

    internal IReadOnlyDictionary<string, string> Declarations { get; }

    internal EmittedNames(StormGrammar grammar, List<StormDiagnostic>? diagnostics = null)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        Declarations = names;
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var types = new HashSet<string>(StringComparer.Ordinal);
        foreach(var declaration in grammar.Declarations.Where(declaration => !IsQualified(declaration.Name)))
        {
            names[declaration.Name] = declaration.Name;
            _ = taken.Add(declaration.Name);
            types.UnionWith(TypesOf(declaration, declaration.Name));
            if(IsToken(declaration))
            {
                if(CanReserveTokenKind(declaration.Name))
                {
                    _ = tokenKinds.Add(declaration.Name);
                }
                else
                {
                    diagnostics?.Add(new StormDiagnostic(
                        StormDiagnosticIds.STORM_UNSUPPORTED_CONSTRUCT,
                        StormDiagnosticSeverity.Error,
                        $"Token name '{declaration.Name}' is reserved in the generated TokenKind enum",
                        grammar.DeclarationPaths[declaration], declaration.Line, declaration.Column));
                }
            }
        }

        foreach(var declaration in grammar.Declarations.Where(declaration => IsQualified(declaration.Name) && !names.ContainsKey(declaration.Name)))
        {
            var stem = declaration.Name.Replace('.', '_');
            var identifier = stem;
            var isToken = IsToken(declaration);
            for(var suffix = 2; taken.Contains(identifier) || TypesOf(declaration, identifier).Any(types.Contains)
                || (isToken && !CanReserveTokenKind(identifier)); suffix++)
            {
                identifier = stem + suffix;
            }

            names[declaration.Name] = identifier;
            _ = taken.Add(identifier);
            types.UnionWith(TypesOf(declaration, identifier));
            if(isToken)
            {
                _ = tokenKinds.Add(identifier);
            }
        }
    }

    internal static IReadOnlyDictionary<string, string> Of(StormGrammar grammar)
    {
        return new EmittedNames(grammar).Declarations;
    }

    private static bool IsToken(StormDeclaration declaration)
    {
        return declaration is StormTokenDecl or StormHiddenTokenDecl;
    }

    private bool CanReserveTokenKind(string name)
    {
        return !tokenKinds.Contains(name) && SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None;
    }

    internal string ReserveSyntheticKind(string stem)
    {
        var name = stem;
        for(var suffix = 2; !tokenKinds.Add(name); suffix++)
        {
            name = stem + "_" + suffix.ToString(CultureInfo.InvariantCulture);
        }

        return name;
    }

    /// <summary>The friendly name for a literal, also used as the stem for a synthetic token kind.</summary>
    internal static string LiteralStem(string literal)
    {
        var stem = new StringBuilder("__SYNTH_");
        foreach(var c in literal)
        {
            if(char.IsLetterOrDigit(c) || c == '_')
            {
                _ = stem.Append(c);
                continue;
            }

            _ = c switch
            {
                '+' => stem.Append("PLUS"),
                '-' => stem.Append("MINUS"),
                '*' => stem.Append("STAR"),
                '/' => stem.Append("SLASH"),
                '=' => stem.Append("EQ"),
                '<' => stem.Append("LT"),
                '>' => stem.Append("GT"),
                '!' => stem.Append("BANG"),
                '&' => stem.Append("AMP"),
                '|' => stem.Append("PIPE"),
                '(' => stem.Append("LPAREN"),
                ')' => stem.Append("RPAREN"),
                '{' => stem.Append("LBRACE"),
                '}' => stem.Append("RBRACE"),
                '[' => stem.Append("LBRACKET"),
                ']' => stem.Append("RBRACKET"),
                '.' => stem.Append("DOT"),
                ',' => stem.Append("COMMA"),
                ':' => stem.Append("COLON"),
                ';' => stem.Append("SEMI"),
                '?' => stem.Append("QUESTION"),
                '@' => stem.Append("AT"),
                '#' => stem.Append("HASH"),
                '%' => stem.Append("PERCENT"),
                '^' => stem.Append("CARET"),
                '~' => stem.Append("TILDE"),
                _ => stem.Append($"U{(int)c:X4}"),
            };
        }

        return stem.ToString();
    }

    internal static string BaseNode(string rule)
    {
        return rule + "Node";
    }

    internal const string DefaultAlternative = "Default";

    internal static string Subtype(string rule, string? alternative)
    {
        return (alternative ?? DefaultAlternative) + BaseNode(rule);
    }

    // Alias allocation also reserves historical spellings (including Default for
    // a shared node or an inline block), so existing qualified APIs never move.
    private static IEnumerable<string> TypesOf(StormDeclaration declaration, string identifier)
    {
        switch(declaration)
        {
            case StormTraitDecl:
                yield return "I" + identifier + "Node";
                break;

            case StormRuleDecl rule:
                yield return BaseNode(identifier);
                var alternatives = rule.Body is StormAlternationExpr alternation ? alternation.Alternatives : [rule.Body];
                foreach(var alternative in alternatives)
                {
                    var named = alternative as StormNamedAlternative;
                    yield return Subtype(identifier, named?.AlternativeName);
                    if((named?.Expression ?? alternative) is StormInlineBlockExpr block)
                    {
                        foreach(var arm in block.LeafArms())
                        {
                            yield return Subtype(identifier, arm.AlternativeName);
                        }
                    }
                }

                break;
        }
    }

    internal static string Of(IReadOnlyDictionary<string, string> names, string name)
    {
        return names.TryGetValue(name, out var identifier) ? identifier : name;
    }

    private static bool IsQualified(string name)
    {
        return name.IndexOf('.') >= 0;
    }
}