using System.Text.RegularExpressions;
using UmlModeler.Core;

namespace UmlModeler.Services;

/// <summary>
/// Típusnevek ellenőrzése (attribútumok, visszatérési értékek, paraméterek).
/// Ismert típus: a C# beépített típusai, néhány gyakori .NET típus, a modell osztályai,
/// interfészei és felsorolásai, valamint ezekből képzett összetett típusok:
/// <c>int?</c>, <c>string[]</c>, <c>List&lt;Kurzus&gt;</c>, <c>Dictionary&lt;string, int&gt;</c>, <c>(int, string)</c>.
/// </summary>
public static class TypeChecker
{
    /// <summary>Beépített és gyakori nem generikus típusok.</summary>
    public static readonly string[] SimpleTypes =
    {
        "bool", "byte", "sbyte", "char", "decimal", "double", "float", "int", "uint", "long", "ulong",
        "short", "ushort", "object", "string", "DateTime", "DateOnly", "TimeOnly", "TimeSpan", "Guid", "Uri"
    };

    /// <summary>Gyakori generikus típusok és a megengedett típusparaméter-szám (legalább, legfeljebb).</summary>
    private static readonly Dictionary<string, (int Min, int Max)> GenericTypes = new()
    {
        ["List"] = (1, 1), ["IList"] = (1, 1), ["IEnumerable"] = (1, 1), ["ICollection"] = (1, 1),
        ["IReadOnlyList"] = (1, 1), ["IReadOnlyCollection"] = (1, 1), ["HashSet"] = (1, 1), ["ISet"] = (1, 1),
        ["SortedSet"] = (1, 1), ["Queue"] = (1, 1), ["Stack"] = (1, 1), ["LinkedList"] = (1, 1),
        ["ObservableCollection"] = (1, 1), ["Nullable"] = (1, 1), ["Task"] = (1, 1), ["Lazy"] = (1, 1),
        ["Dictionary"] = (2, 2), ["IDictionary"] = (2, 2), ["IReadOnlyDictionary"] = (2, 2),
        ["SortedDictionary"] = (2, 2), ["SortedList"] = (2, 2), ["KeyValuePair"] = (2, 2),
        ["Func"] = (1, 17), ["Action"] = (1, 16), ["Tuple"] = (1, 8)
    };

    /// <summary>Nem generikus, de típusparaméter nélkül is használható .NET típusok.</summary>
    private static readonly HashSet<string> NonGenericFrameworkTypes = new() { "Task", "Action" };

    private static readonly HashSet<string> IntegerTypes = new() { "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong" };
    private static readonly HashSet<string> RealTypes = new() { "float", "double", "decimal" };

    /// <summary>Ajánlott típusok a szerkesztő legördülő listájához.</summary>
    public static List<string> Suggestions(UmlModel model, bool includeVoid)
    {
        var list = new List<string>();
        if (includeVoid) list.Add("void");
        list.AddRange(SimpleTypes);
        list.AddRange(model.Classes.Select(c => c.Name).Where(CSharpNames.IsValidIdentifier).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase));
        foreach (var c in model.Classes.Where(c => CSharpNames.IsValidIdentifier(c.Name) && c.Kind != ClassKind.Enumeration))
            list.Add($"List<{c.Name}>");
        list.AddRange(new[] { "List<string>", "List<int>", "Dictionary<string, int>", "int?", "string[]" });
        return list.Distinct().ToList();
    }

    /// <summary>A típus hibaüzenete, vagy null, ha a típus helyes.</summary>
    public static string? Check(string? type, UmlModel model, bool allowVoid)
    {
        if (string.IsNullOrWhiteSpace(type)) return "nincs megadva típus";
        var text = type.Trim();
        if (text == "void") return allowVoid ? null : "a „void” csak visszatérési típus lehet";

        try
        {
            var parser = new Parser(text, model);
            parser.ParseType();
            parser.SkipSpaces();
            if (!parser.AtEnd) return $"érvénytelen típus: „{text}” (váratlan karakter: „{parser.Rest}”)";
            return parser.Error;
        }
        catch (FormatException ex)
        {
            return $"érvénytelen típus: „{text}” ({ex.Message})";
        }
    }

    /// <summary>
    /// Paraméterlista ellenőrzése, pl. „int x, List&lt;Kurzus&gt; kurzusok, string nev = ""”.
    /// Visszaadja a hibák listáját (üres, ha minden rendben).
    /// </summary>
    public static List<string> CheckParameters(string? parameters, UmlModel model)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(parameters)) return errors;

        var names = new HashSet<string>();
        foreach (var raw in SplitTopLevel(parameters, ','))
        {
            var part = raw.Trim();
            if (part.Length == 0)
            {
                errors.Add("üres paraméter a listában");
                continue;
            }
            int eq = IndexOfTopLevel(part, '=');
            if (eq >= 0) part = part[..eq].Trim();
            part = Regex.Replace(part, @"^(ref|out|in|params|this)\s+", "");

            int space = LastTopLevelSpace(part);
            if (space <= 0)
            {
                errors.Add($"„{raw.Trim()}”: hiányzik a paraméter neve vagy típusa (helyesen pl. „int darab”)");
                continue;
            }
            var typePart = part[..space].Trim();
            var namePart = part[(space + 1)..].Trim();
            if (!CSharpNames.IsValidIdentifier(namePart))
                errors.Add($"„{namePart}” nem érvényes paraméternév");
            else if (!names.Add(namePart))
                errors.Add($"a(z) „{namePart}” paraméternév többször szerepel");
            var typeError = Check(typePart, model, allowVoid: false);
            if (typeError != null) errors.Add($"{namePart}: {typeError}");
        }
        return errors;
    }

    /// <summary>Az alapértelmezett érték és a típus összeférhetősége (null: rendben vagy nem ellenőrizhető).</summary>
    public static string? CheckDefaultValue(string? type, string? value, UmlModel model)
    {
        if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(type)) return null;
        var t = type.Trim();
        var v = value.Trim();
        bool nullable = t.EndsWith('?');
        var core = t.TrimEnd('?');

        if (v == "null")
            return nullable || !(IntegerTypes.Contains(core) || RealTypes.Contains(core) || core is "bool" or "char" ||
                                 model.Classes.Any(c => c.Name == core && c.Kind == ClassKind.Enumeration))
                ? null
                : $"a(z) {t} típusnak nem lehet null értéke";

        if (IntegerTypes.Contains(core))
            return Regex.IsMatch(v, @"^-?\d+$") ? null : $"„{v}” nem egész szám (típus: {t})";
        if (RealTypes.Contains(core))
            return Regex.IsMatch(v, @"^-?\d+([.,]\d+)?[fFmMdD]?$") ? null : $"„{v}” nem szám (típus: {t})";
        if (core == "bool")
            return v is "true" or "false" ? null : $"logikai értéknél csak true vagy false lehet (most: „{v}”)";
        if (core == "string")
            return v.Length >= 2 && v[0] == '"' && v[^1] == '"' ? null : $"a szöveg értékét idézőjelbe kell tenni: \"{v.Trim('"')}\"";
        if (core == "char")
            return Regex.IsMatch(v, @"^'(\\.|[^'\\])'$") ? null : $"karakter értéke egy aposztrófok közé tett karakter lehet, pl. 'a'";

        var enumClass = model.Classes.FirstOrDefault(c => c.Name == core && c.Kind == ClassKind.Enumeration);
        if (enumClass != null)
        {
            var literal = v.StartsWith(core + ".", StringComparison.Ordinal) ? v[(core.Length + 1)..] : null;
            return literal != null && enumClass.Attributes.Any(a => a.Name == literal)
                ? null
                : $"a(z) {core} felsorolás értéke „{core}.Literál” alakú lehet ({string.Join(", ", enumClass.Attributes.Select(a => a.Name))})";
        }
        return null;
    }

    // ------------------------------------------------------------------ segédfüggvények

    private static IEnumerable<string> SplitTopLevel(string text, char separator)
    {
        int depth = 0, start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '<' or '(' or '[') depth++;
            else if (c is '>' or ')' or ']') depth--;
            else if (c == separator && depth == 0)
            {
                yield return text[start..i];
                start = i + 1;
            }
        }
        yield return text[start..];
    }

    private static int IndexOfTopLevel(string text, char ch)
    {
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '<' or '(' or '[') depth++;
            else if (c is '>' or ')' or ']') depth--;
            else if (c == ch && depth == 0) return i;
        }
        return -1;
    }

    private static int LastTopLevelSpace(string text)
    {
        int depth = 0, last = -1;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '<' or '(' or '[') depth++;
            else if (c is '>' or ')' or ']') depth--;
            else if (char.IsWhiteSpace(c) && depth == 0) last = i;
        }
        return last;
    }

    /// <summary>Egyszerű rekurzív leszálló elemző a C# típusszintaxis egy részhalmazára.</summary>
    private sealed class Parser
    {
        private readonly string _text;
        private readonly UmlModel _model;
        private int _pos;

        public Parser(string text, UmlModel model)
        {
            _text = text;
            _model = model;
        }

        public string? Error { get; private set; }
        public bool AtEnd => _pos >= _text.Length;
        public string Rest => _text[_pos..];

        public void SkipSpaces()
        {
            while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++;
        }

        private bool Accept(char c)
        {
            SkipSpaces();
            if (_pos < _text.Length && _text[_pos] == c)
            {
                _pos++;
                return true;
            }
            return false;
        }

        private void Expect(char c)
        {
            if (!Accept(c)) throw new FormatException($"hiányzó „{c}”");
        }

        public void ParseType()
        {
            SkipSpaces();
            if (Accept('('))
            {
                // Tuple: (int, string nev)
                int count = 0;
                do
                {
                    ParseType();
                    SkipSpaces();
                    if (_pos < _text.Length && (char.IsLetter(_text[_pos]) || _text[_pos] == '_')) ReadIdentifier();
                    count++;
                } while (Accept(','));
                Expect(')');
                if (count < 2) Report("a tuple-nek legalább két eleme kell");
            }
            else
            {
                var name = ReadQualifiedName();
                int argCount = 0;
                if (Accept('<'))
                {
                    do
                    {
                        ParseType();
                        argCount++;
                    } while (Accept(','));
                    Expect('>');
                }
                Validate(name, argCount);
            }

            // Utótagok: ? és [] (akár többször, pl. int[][] vagy int[,])
            while (true)
            {
                if (Accept('?')) continue;
                if (Accept('['))
                {
                    while (Accept(',')) { }
                    Expect(']');
                    continue;
                }
                break;
            }
        }

        private string ReadIdentifier()
        {
            SkipSpaces();
            int start = _pos;
            while (_pos < _text.Length && (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] == '_')) _pos++;
            if (start == _pos) throw new FormatException("típusnév hiányzik");
            return _text[start.._pos];
        }

        private string ReadQualifiedName()
        {
            var name = ReadIdentifier();
            while (_pos < _text.Length && _text[_pos] == '.')
            {
                _pos++;
                name += "." + ReadIdentifier();
            }
            return name;
        }

        private void Validate(string qualifiedName, int argCount)
        {
            // Névtérrel minősített nevet (System.Collections.Generic.List) az utolsó tagja alapján ellenőrzünk.
            var name = qualifiedName.Contains('.') ? qualifiedName[(qualifiedName.LastIndexOf('.') + 1)..] : qualifiedName;
            if (name == "String") name = "string";
            if (name is "Int32") name = "int";
            if (name is "Boolean") name = "bool";

            bool modelType = _model.Classes.Any(c => c.Name == name);
            bool simple = SimpleTypes.Contains(name);

            if (argCount == 0)
            {
                if (modelType || simple || NonGenericFrameworkTypes.Contains(name)) return;
                if (name == "void") { Report("a „void” nem lehet típusparaméter vagy összetett típus része"); return; }
                if (GenericTypes.ContainsKey(name)) { Report($"a(z) {name} típusnak típusparaméter kell (pl. {name}<int>)"); return; }
                Report($"ismeretlen típus: „{name}” (nincs ilyen osztály a modellben, és nem is beépített típus)");
                return;
            }

            if (modelType || simple) { Report($"a(z) {name} nem generikus típus"); return; }
            if (!GenericTypes.TryGetValue(name, out var arity)) { Report($"ismeretlen generikus típus: „{name}”"); return; }
            if (argCount < arity.Min || argCount > arity.Max)
                Report(arity.Min == arity.Max
                    ? $"a(z) {name} típusnak {arity.Min} típusparamétere van (most {argCount})"
                    : $"a(z) {name} típusnak {arity.Min}–{arity.Max} típusparamétere lehet (most {argCount})");
        }

        private void Report(string message) => Error ??= message;
    }
}

/// <summary>Multiplicitás (pl. 1, 0..1, *, 0..*, 2..5) ellenőrzése és értelmezése.</summary>
public static class Multiplicity
{
    private static readonly Regex Single = new(@"^\s*(\d+|\*)\s*$", RegexOptions.Compiled);
    private static readonly Regex Range = new(@"^\s*(\d+)\s*\.\.\s*(\d+|\*)\s*$", RegexOptions.Compiled);

    /// <summary>Hibaüzenet, vagy null, ha a multiplicitás üres vagy helyes.</summary>
    public static string? Error(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (Single.IsMatch(text)) return null;
        var m = Range.Match(text);
        if (!m.Success)
            return $"érvénytelen multiplicitás: „{text.Trim()}” (helyes alakok: 1, 0..1, *, 0..*, 1..5)";
        if (m.Groups[2].Value != "*" && long.Parse(m.Groups[1].Value) > long.Parse(m.Groups[2].Value))
            return $"a(z) „{text.Trim()}” multiplicitásban az alsó korlát nagyobb a felsőnél";
        if (m.Groups[2].Value == "0")
            return $"a(z) „{text.Trim()}” multiplicitás felső korlátja nem lehet 0";
        return null;
    }

    /// <summary>A felső korlát (null: korlátlan vagy érvénytelen/üres).</summary>
    public static long? Upper(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || Error(text) != null) return null;
        var s = Single.Match(text);
        if (s.Success) return s.Groups[1].Value == "*" ? null : long.Parse(s.Groups[1].Value);
        var r = Range.Match(text);
        return r.Groups[2].Value == "*" ? null : long.Parse(r.Groups[2].Value);
    }
}
