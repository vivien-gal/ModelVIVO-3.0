using System.Globalization;
using System.Windows.Data;

namespace UmlModeler.Core;

/// <summary>Az UML-elemek szöveges megjelenítése (diagram, modellböngésző, legördülő listák).</summary>
public static class UmlFormat
{
    public static UmlVisibility[] Visibilities { get; } = Enum.GetValues<UmlVisibility>();
    public static ClassKind[] ClassKinds { get; } = Enum.GetValues<ClassKind>();
    public static RelationshipKind[] RelationshipKinds { get; } = Enum.GetValues<RelationshipKind>();
    public static StateKind[] StateKinds { get; } = Enum.GetValues<StateKind>();
    public static LifelineKind[] LifelineKinds { get; } = Enum.GetValues<LifelineKind>();
    public static MessageKind[] MessageKinds { get; } = Enum.GetValues<MessageKind>();
    public static FragmentKind[] FragmentKinds { get; } = Enum.GetValues<FragmentKind>();
    public static ActivityNodeKind[] ActivityNodeKinds { get; } = Enum.GetValues<ActivityNodeKind>();
    public static ActivityFlowKind[] ActivityFlowKinds { get; } = Enum.GetValues<ActivityFlowKind>();

    public static string KindName(ActivityFlowKind k) => k == ActivityFlowKind.Object ? "Objektumfolyam" : "Vezérlési folyam";

    public static string KindName(ActivityNodeKind k) => k switch
    {
        ActivityNodeKind.Initial => "Kezdőcsomópont",
        ActivityNodeKind.Action => "Akció",
        ActivityNodeKind.Object => "Objektumcsomópont",
        ActivityNodeKind.Decision => "Döntés",
        ActivityNodeKind.Merge => "Összevonás (merge)",
        ActivityNodeKind.Fork => "Elágaztatás (fork)",
        ActivityNodeKind.Join => "Szinkronizáció (join)",
        ActivityNodeKind.Final => "Tevékenység vége",
        ActivityNodeKind.FlowFinal => "Folyam vége",
        ActivityNodeKind.SendSignal => "Jelküldés (esemény küldése)",
        ActivityNodeKind.AcceptEvent => "Jelfogadás (esemény fogadása)",
        ActivityNodeKind.TimeEvent => "Időesemény",
        _ => k.ToString()
    };

    /// <summary>Folyam felirata: [feltétel] név.</summary>
    public static string FlowLabel(UmlActivityFlow f)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(f.Guard)) parts.Add($"[{f.Guard.Trim()}]");
        if (!string.IsNullOrWhiteSpace(f.Name)) parts.Add(f.Name.Trim());
        return string.Join(" ", parts);
    }

    public static string ActivityNode(UmlActivityNode n) =>
        n.Kind is ActivityNodeKind.Action or ActivityNodeKind.Object ? n.Name : $"{n.Name} – {KindName(n.Kind).ToLowerInvariant()}";

    /// <summary>Az eseménycsomópontok (jelküldés, jelfogadás, időesemény).</summary>
    public static bool IsEventNode(ActivityNodeKind k) =>
        k is ActivityNodeKind.SendSignal or ActivityNodeKind.AcceptEvent or ActivityNodeKind.TimeEvent;

    public static string Flow(UmlActivityFlow f, UmlActivity a)
    {
        var s = $"{a.FindNode(f.SourceId)?.Name ?? "?"} → {a.FindNode(f.TargetId)?.Name ?? "?"}";
        var label = FlowLabel(f);
        return label.Length == 0 ? s : $"{s}  {label}";
    }

    public static string KindName(LifelineKind k) => k switch
    {
        LifelineKind.Actor => "Aktor",
        _ => "Objektum"
    };

    public static string KindName(MessageKind k) => k switch
    {
        MessageKind.Synchronous => "Szinkron hívás",
        MessageKind.Asynchronous => "Aszinkron üzenet",
        MessageKind.Reply => "Válasz",
        MessageKind.Create => "Létrehozás «create»",
        MessageKind.Destroy => "Megszüntetés «destroy»",
        _ => k.ToString()
    };

    public static string KindName(FragmentKind k) => k switch
    {
        FragmentKind.Alt => "alt – elágazás",
        FragmentKind.Opt => "opt – opcionális",
        FragmentKind.Loop => "loop – ciklus",
        FragmentKind.Par => "par – párhuzamos",
        FragmentKind.Break => "break – kilépés",
        FragmentKind.Critical => "critical – kritikus szakasz",
        _ => k.ToString()
    };

    /// <summary>A fragmens kulcsszava a diagram keretén (alt, opt, loop…).</summary>
    public static string Keyword(FragmentKind k) => k.ToString().ToLowerInvariant();

    /// <summary>Életvonal felirata: „név : Osztály”, „:Osztály” vagy „név”.</summary>
    public static string Lifeline(UmlLifeline l, UmlModel model)
    {
        var cls = model.FindClass(l.ClassId);
        var name = l.Name?.Trim() ?? "";
        if (cls == null) return name.Length == 0 ? "(névtelen)" : name;
        return name.Length == 0 ? $":{cls.Name}" : $"{name} : {cls.Name}";
    }

    /// <summary>Üzenet felirata sorszámmal, pl. „2: Felvesz(h)”.</summary>
    public static string Message(UmlMessage m, int index)
    {
        var name = m.Name?.Trim() ?? "";
        var args = m.Arguments?.Trim() ?? "";
        var text = m.Kind switch
        {
            MessageKind.Reply => name,
            MessageKind.Create => $"«create» {(name.Length == 0 ? "" : $"{name}({args})")}".TrimEnd(),
            MessageKind.Destroy => "«destroy»",
            _ => $"{name}({args})"
        };
        return $"{index + 1}: {text}";
    }

    public static string MessageWithEnds(UmlMessage m, int index, UmlSequenceDiagram d, UmlModel model)
    {
        var source = d.FindLifeline(m.SourceId);
        var target = d.FindLifeline(m.TargetId);
        return $"{Message(m, index)}   ({(source == null ? "?" : Lifeline(source, model))} → {(target == null ? "?" : Lifeline(target, model))})";
    }

    public static string KindName(StateKind k) => k switch
    {
        StateKind.Initial => "Kezdőállapot",
        StateKind.State => "Állapot",
        StateKind.Choice => "Döntési pont (choice)",
        StateKind.Final => "Végállapot",
        StateKind.ShallowHistory => "Sekély előzmény (H)",
        StateKind.DeepHistory => "Mély előzmény (H*)",
        StateKind.Fork => "Elágaztatás (fork)",
        StateKind.Join => "Szinkronizáció (join)",
        StateKind.EntryPoint => "Belépési pont",
        StateKind.ExitPoint => "Kilépési pont",
        _ => k.ToString()
    };

    /// <summary>Átmenet felirata UML szerint: esemény [feltétel] / akció.</summary>
    public static string TransitionLabel(UmlTransition t)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(t.Trigger)) parts.Add(t.Trigger.Trim());
        if (!string.IsNullOrWhiteSpace(t.Guard)) parts.Add($"[{t.Guard.Trim()}]");
        if (!string.IsNullOrWhiteSpace(t.Effect)) parts.Add($"/ {t.Effect.Trim()}");
        return string.Join(" ", parts);
    }

    public static string Transition(UmlTransition t, UmlStateMachine m)
    {
        var s = $"{m.FindState(t.SourceId)?.Name ?? "?"} → {m.FindState(t.TargetId)?.Name ?? "?"}";
        var label = TransitionLabel(t);
        return label.Length == 0 ? s : $"{s}  {label}";
    }

    public static string Symbol(UmlVisibility v) => v switch
    {
        UmlVisibility.Public => "+",
        UmlVisibility.Private => "-",
        UmlVisibility.Protected => "#",
        _ => "~"
    };

    public static string Attribute(UmlAttribute a, ClassKind owner)
    {
        if (owner == ClassKind.Enumeration) return a.Name;
        var s = $"{Symbol(a.Visibility)} {a.Name} : {a.Type}";
        if (!string.IsNullOrWhiteSpace(a.DefaultValue)) s += $" = {a.DefaultValue}";
        return s;
    }

    public static string Operation(UmlOperation o) =>
        $"{Symbol(o.Visibility)} {o.Name}({o.Parameters}) : {ReturnType(o)}";

    public static string ReturnType(UmlOperation o) =>
        string.IsNullOrWhiteSpace(o.ReturnType) ? "void" : o.ReturnType.Trim();

    public static string? Stereotype(ClassKind k) => k switch
    {
        ClassKind.Interface => "«interface»",
        ClassKind.Enumeration => "«enumeration»",
        ClassKind.AbstractClass => "«abstract»",
        _ => null
    };

    public static string KindName(ClassKind k) => k switch
    {
        ClassKind.Class => "Osztály",
        ClassKind.AbstractClass => "Absztrakt osztály",
        ClassKind.Interface => "Interfész",
        ClassKind.Enumeration => "Felsorolás (enum)",
        _ => k.ToString()
    };

    public static string KindName(RelationshipKind k) => k switch
    {
        RelationshipKind.Association => "Asszociáció",
        RelationshipKind.Generalization => "Öröklés (generalizáció)",
        RelationshipKind.Realization => "Megvalósítás (realizáció)",
        RelationshipKind.Aggregation => "Aggregáció",
        RelationshipKind.Composition => "Kompozíció",
        RelationshipKind.Dependency => "Függőség",
        _ => k.ToString()
    };

    /// <summary>Mit jelent a forrás és a cél az adott kapcsolatfajtánál.</summary>
    public static string DirectionHint(RelationshipKind k) => k switch
    {
        RelationshipKind.Generalization => "forrás = leszármazott, cél = ős",
        RelationshipKind.Realization => "forrás = osztály, cél = interfész",
        RelationshipKind.Aggregation => "forrás = egész, cél = rész",
        RelationshipKind.Composition => "forrás = egész, cél = rész (élettartam-függés)",
        RelationshipKind.Dependency => "forrás = használó, cél = használt",
        _ => "forrás → cél irányban navigálható"
    };

    public static string Relationship(UmlRelationship r, UmlModel m)
    {
        var s = $"{m.FindClass(r.SourceId)?.Name ?? "?"} → {m.FindClass(r.TargetId)?.Name ?? "?"} ({KindName(r.Kind)})";
        if (!string.IsNullOrWhiteSpace(r.Name)) s += $" „{r.Name}”";
        return s;
    }

    public static string Display(object? value) => value switch
    {
        ClassKind k => KindName(k),
        RelationshipKind r => KindName(r),
        StateKind s => KindName(s),
        LifelineKind l => KindName(l),
        MessageKind m => KindName(m),
        FragmentKind f => KindName(f),
        ActivityNodeKind a => KindName(a),
        ActivityFlowKind af => KindName(af),
        UmlVisibility v => $"{Symbol(v)} {v.ToString().ToLowerInvariant()}",
        null => "",
        _ => value.ToString() ?? ""
    };
}

/// <summary>Felsorolási értékek magyar megjelenítése a legördülő listákban.</summary>
public class EnumDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        UmlFormat.Display(value);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
