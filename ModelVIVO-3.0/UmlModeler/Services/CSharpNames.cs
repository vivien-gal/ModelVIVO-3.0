using System.Text.RegularExpressions;

namespace UmlModeler.Services;

/// <summary>C# azonosítókkal kapcsolatos segédfüggvények.</summary>
public static class CSharpNames
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked",
        "class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else",
        "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
        "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
        "long", "namespace", "new", "null", "object", "operator", "out", "override", "params",
        "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed",
        "short", "sizeof", "stackalloc", "static", "string", "struct", "switch", "this",
        "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort",
        "using", "virtual", "void", "volatile", "while"
    };

    private static readonly Regex IdentifierRegex = new(@"^[\p{L}_][\p{L}\p{Nd}_]*$", RegexOptions.Compiled);

    /// <summary>Érvényes C# azonosító-e (betűvel vagy _-sal kezdődik, nem kulcsszó).</summary>
    public static bool IsValidIdentifier(string? name) =>
        !string.IsNullOrWhiteSpace(name) && IdentifierRegex.IsMatch(name) && !Keywords.Contains(name);

    /// <summary>Szövegből érvényes azonosítót készít (pl. a modell nevéből névteret).</summary>
    public static string ToIdentifier(string? text, string fallback)
    {
        var s = Regex.Replace(text ?? "", @"[^\p{L}\p{Nd}_]", "");
        if (s.Length == 0) return fallback;
        if (char.IsDigit(s[0])) s = "_" + s;
        return Keywords.Contains(s) ? "@" + s : s;
    }

    /// <summary>
    /// Tetszőleges szövegből PascalCase azonosítót készít: „harc vege” → „HarcVege”,
    /// „hp > 0” → „Hp0”. Kulcsszó vagy számmal kezdődő eredmény elé „_” kerül.
    /// </summary>
    public static string ToPascalIdentifier(string? text, string fallback)
    {
        if (IsValidIdentifier(text?.Trim())) return text!.Trim();
        var parts = Regex.Split(text ?? "", @"[^\p{L}\p{Nd}_]+").Where(p => p.Length > 0);
        var s = string.Concat(parts.Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
        if (s.Length == 0) return fallback;
        if (char.IsDigit(s[0]) || Keywords.Contains(s)) s = "_" + s;
        return s;
    }

    public static string ToCamelCase(string name) =>
        string.IsNullOrEmpty(name) ? name : char.ToLowerInvariant(name[0]) + name[1..];
}
