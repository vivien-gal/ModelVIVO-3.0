using System.Collections.ObjectModel;

namespace UmlModeler.Core;

/// <summary>Az életvonal megjelenése: objektum (téglalap) vagy aktor (pálcikaember).</summary>
public enum LifelineKind { Object, Actor }

/// <summary>Az üzenetek fajtái.</summary>
public enum MessageKind { Synchronous, Asynchronous, Reply, Create, Destroy }

/// <summary>Kombinált fragmensek operátorai.</summary>
public enum FragmentKind { Alt, Opt, Loop, Par, Break, Critical }

/// <summary>Életvonal: egy résztvevő (objektum vagy aktor) a szekvenciadiagramon.</summary>
public class UmlLifeline : ObservableObject
{
    private string _name = "objektum";
    private LifelineKind _kind = LifelineKind.Object;
    private string _classId = "";
    private double _x;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>A résztvevő neve (pl. „h”). Üres is lehet: ekkor „:Osztály” a felirat.</summary>
    public string Name { get => _name; set => Set(ref _name, value); }

    public LifelineKind Kind { get => _kind; set => Set(ref _kind, value); }

    /// <summary>A résztvevő típusa: egy osztály azonosítója az osztálydiagramról (üres: nincs).</summary>
    public string ClassId { get => _classId; set => Set(ref _classId, value); }

    /// <summary>Az életvonal középvonalának vízszintes helye.</summary>
    public double X { get => _x; set => Set(ref _x, value); }
}

/// <summary>Üzenet két életvonal között. A diagramon a gyűjteménybeli sorrend adja az időrendet.</summary>
public class UmlMessage : ObservableObject
{
    private string _sourceId = "";
    private string _targetId = "";
    private MessageKind _kind = MessageKind.Synchronous;
    private string _name = "uzenet";
    private string _arguments = "";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SourceId { get => _sourceId; set => Set(ref _sourceId, value); }
    public string TargetId { get => _targetId; set => Set(ref _targetId, value); }
    public MessageKind Kind { get => _kind; set => Set(ref _kind, value); }

    /// <summary>A hívott művelet neve (válasznál a visszatérési érték).</summary>
    public string Name { get => _name; set => Set(ref _name, value); }

    /// <summary>Az átadott argumentumok, pl. „kurzus, 3”.</summary>
    public string Arguments { get => _arguments; set => Set(ref _arguments, value); }
}

/// <summary>
/// A kombinált fragmens egy további régiója (operandusa): a <see cref="StartMessageId"/> üzenettel kezdődik,
/// és a következő régióig (vagy a keret végéig) tart. Az első régió a fragmens elejétől indul.
/// </summary>
public class UmlOperand : ObservableObject
{
    private string _startMessageId = "";
    private string _guard = "";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>
    /// A régió első üzenete. Üres értéket nem fogad el: a legördülő lista frissítésekor a WPF
    /// átmenetileg null-t írhat vissza, ez ne veszítse el a beállítást.
    /// </summary>
    public string StartMessageId
    {
        get => _startMessageId;
        set { if (!string.IsNullOrEmpty(value)) Set(ref _startMessageId, value); }
    }

    /// <summary>A régió őrfeltétele (pl. „van szabad hely”, „else”).</summary>
    public string Guard { get => _guard; set => Set(ref _guard, value); }
}

/// <summary>
/// Kombinált fragmens (alt, opt, loop, par…): az első és az utolsó üzenete közötti szakaszt foglalja keretbe.
/// Az első régió feltétele a <see cref="Condition"/>; a további régiókat (operandusokat) az
/// <see cref="Operands"/> sorolja fel, szaggatott vonal választja el őket.
/// </summary>
public class UmlFragment : ObservableObject
{
    private FragmentKind _kind = FragmentKind.Opt;
    private string _condition = "";
    private string _startMessageId = "";
    private string _endMessageId = "";
    private string _elseMessageId = "";
    private string _elseCondition = "else";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public FragmentKind Kind { get => _kind; set => Set(ref _kind, value); }

    /// <summary>Az (első) ág feltétele, pl. „van szabad hely” vagy ciklusnál „minden kurzusra”.</summary>
    public string Condition { get => _condition; set => Set(ref _condition, value); }

    public string StartMessageId { get => _startMessageId; set => Set(ref _startMessageId, value); }
    public string EndMessageId { get => _endMessageId; set => Set(ref _endMessageId, value); }

    /// <summary>A második, harmadik… régió (alt, par esetén).</summary>
    public ObservableCollection<UmlOperand> Operands { get; set; } = new();

    /// <summary>Régi (0.5 előtti) mentésekből: az egyetlen else ág első üzenete. Betöltéskor operandussá alakul.</summary>
    public string ElseMessageId { get => _elseMessageId; set => Set(ref _elseMessageId, value); }

    /// <summary>Régi mentésekből: az else ág feltétele.</summary>
    public string ElseCondition { get => _elseCondition; set => Set(ref _elseCondition, value); }

    /// <summary>A régi else-mezők átalakítása operandussá.</summary>
    public void MigrateLegacyElse()
    {
        if (string.IsNullOrEmpty(ElseMessageId)) return;
        if (Operands.All(o => o.StartMessageId != ElseMessageId))
            Operands.Add(new UmlOperand { StartMessageId = ElseMessageId, Guard = string.IsNullOrWhiteSpace(ElseCondition) ? "else" : ElseCondition });
        ElseMessageId = "";
    }
}

/// <summary>Szekvenciadiagram (UML interakció): életvonalak, időrendben rendezett üzenetek és fragmensek.</summary>
public class UmlSequenceDiagram : ObservableObject
{
    private string _name = "Szekvencia";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => _name; set => Set(ref _name, value); }

    public ObservableCollection<UmlLifeline> Lifelines { get; set; } = new();
    public ObservableCollection<UmlMessage> Messages { get; set; } = new();
    public ObservableCollection<UmlFragment> Fragments { get; set; } = new();

    public UmlLifeline? FindLifeline(string? id) => id == null ? null : Lifelines.FirstOrDefault(l => l.Id == id);

    public UmlMessage? FindMessage(string? id) => id == null ? null : Messages.FirstOrDefault(m => m.Id == id);

    public int IndexOf(string? messageId)
    {
        for (int i = 0; i < Messages.Count; i++)
            if (Messages[i].Id == messageId) return i;
        return -1;
    }

    /// <summary>A fragmens első és utolsó üzenetének indexe (növekvő sorrendben), vagy null, ha érvénytelen.</summary>
    public (int Start, int End)? RangeOf(UmlFragment f)
    {
        int s = IndexOf(f.StartMessageId), e = IndexOf(f.EndMessageId);
        if (s < 0 || e < 0) return null;
        return s <= e ? (s, e) : (e, s);
    }

    /// <summary>Törli az üzenetet; a rá hivatkozó fragmenseket szűkíti vagy törli.</summary>
    public void RemoveMessage(UmlMessage message)
    {
        int index = IndexOf(message.Id);
        foreach (var f in Fragments.ToList())
        {
            var range = RangeOf(f);
            if (range == null) continue;
            var (s, e) = range.Value;

            // A törölt üzenettel kezdődő régió a következő üzenettel kezdődik (ha az még a kereten belül van).
            foreach (var operand in f.Operands.Where(o => o.StartMessageId == message.Id).ToList())
            {
                var next = index + 1 <= e ? Messages[index + 1].Id : null;
                if (next == null || f.Operands.Any(o => o != operand && o.StartMessageId == next)) f.Operands.Remove(operand);
                else operand.StartMessageId = next;
            }

            if (s == e && s == index)
            {
                Fragments.Remove(f);
                continue;
            }
            if (index == s) f.StartMessageId = Messages[s + 1].Id;
            if (index == e) f.EndMessageId = Messages[e - 1].Id;
            foreach (var operand in f.Operands.Where(o => o.StartMessageId == f.StartMessageId).ToList())
                f.Operands.Remove(operand);
        }
        Messages.Remove(message);
    }

    /// <summary>Törli az életvonalat a hozzá kapcsolódó üzenetekkel együtt.</summary>
    public void RemoveLifeline(UmlLifeline lifeline)
    {
        foreach (var m in Messages.Where(m => m.SourceId == lifeline.Id || m.TargetId == lifeline.Id).ToList())
            RemoveMessage(m);
        Lifelines.Remove(lifeline);
    }

    /// <summary>A fragmens régióinak kezdő indexei (az első régió a fragmens eleje), növekvő sorrendben.</summary>
    public List<(int Start, string Guard)> RegionsOf(UmlFragment f)
    {
        var result = new List<(int Start, string Guard)>();
        var range = RangeOf(f);
        if (range == null) return result;
        result.Add((range.Value.Start, f.Condition));
        foreach (var o in f.Operands)
        {
            int i = IndexOf(o.StartMessageId);
            if (i > range.Value.Start && i <= range.Value.End) result.Add((i, o.Guard));
        }
        return result.OrderBy(x => x.Start).ToList();
    }

    public string CreateUniqueLifelineName(string baseName)
    {
        int i = 1;
        while (Lifelines.Any(l => l.Name == baseName + i)) i++;
        return baseName + i;
    }
}
