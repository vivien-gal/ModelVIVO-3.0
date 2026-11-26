using System.Collections.ObjectModel;

namespace UmlModeler.Core;

/// <summary>Az állapotgép csomópontjainak fajtái.</summary>
public enum StateKind { Initial, State, Choice, Final, ShallowHistory, DeepHistory, Fork, Join, EntryPoint, ExitPoint }

/// <summary>
/// Állapot vagy pszeudoállapot az állapotgépben. A <see cref="ParentId"/> adja a hierarchiát:
/// egy normál állapot, amelynek vannak alállapotai, összetett állapot.
/// </summary>
public class UmlState : ObservableObject
{
    private string _name = "Allapot";
    private StateKind _kind = StateKind.State;
    private string _parentId = "";
    private string _entryAction = "";
    private string _doActivity = "";
    private string _exitAction = "";
    private double _x;
    private double _y;
    private double _width;
    private double _height;
    private int _regionIndex;
    private int _regionCount = 1;
    private bool _isVertical;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => _name; set => Set(ref _name, value); }
    public StateKind Kind { get => _kind; set => Set(ref _kind, value); }

    /// <summary>Az összetett (szülő) állapot azonosítója; üres: legfelső szint.</summary>
    public string ParentId { get => _parentId; set => Set(ref _parentId, value); }

    /// <summary>Belépéskor végrehajtott akció.</summary>
    public string EntryAction { get => _entryAction; set => Set(ref _entryAction, value); }

    /// <summary>Az állapotban végzett tevékenység.</summary>
    public string DoActivity { get => _doActivity; set => Set(ref _doActivity, value); }

    /// <summary>Kilépéskor végrehajtott akció.</summary>
    public string ExitAction { get => _exitAction; set => Set(ref _exitAction, value); }

    public double X { get => _x; set => Set(ref _x, value); }
    public double Y { get => _y; set => Set(ref _y, value); }

    /// <summary>Legalább ekkora szélesség (0: a tartalomhoz igazodik). Összetett állapotnál a terület mérete.</summary>
    public double Width { get => _width; set => Set(ref _width, value); }

    /// <summary>Legalább ekkora magasság (0: a tartalomhoz igazodik).</summary>
    public double Height { get => _height; set => Set(ref _height, value); }

    /// <summary>Alállapotnál: a szülő hányadik (0-tól számozott) párhuzamos régiójában van.</summary>
    public int RegionIndex { get => _regionIndex; set => Set(ref _regionIndex, Math.Max(0, value)); }

    /// <summary>Összetett állapotnál: a párhuzamos (ortogonális) régiók száma (1: nincs párhuzamosság).</summary>
    public int RegionCount { get => _regionCount; set => Set(ref _regionCount, Math.Max(1, value)); }

    /// <summary>Fork/join esetén: függőleges (igaz) vagy vízszintes (hamis) a sáv.</summary>
    public bool IsVertical { get => _isVertical; set => Set(ref _isVertical, value); }
}

/// <summary>
/// Átmenet két állapot között. Felirata UML szerint: esemény [feltétel] / akció.
/// </summary>
public class UmlTransition : ObservableObject
{
    private string _sourceId = "";
    private string _targetId = "";
    private string _trigger = "";
    private string _guard = "";
    private string _effect = "";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SourceId { get => _sourceId; set => Set(ref _sourceId, value); }
    public string TargetId { get => _targetId; set => Set(ref _targetId, value); }

    /// <summary>A kiváltó esemény (üres: befejeződési átmenet).</summary>
    public string Trigger { get => _trigger; set => Set(ref _trigger, value); }

    /// <summary>Őrfeltétel (üres vagy „else”: mindig igaz / az egyéb ág).</summary>
    public string Guard { get => _guard; set => Set(ref _guard, value); }

    /// <summary>Az átmenet akciója.</summary>
    public string Effect { get => _effect; set => Set(ref _effect, value); }
}

/// <summary>
/// Állapotgép: hierarchikus állapotok és átmenetek. Opcionálisan egy osztályhoz (kontextus)
/// tartozik, amelynek a viselkedését írja le – ahogy a Modelióban is.
/// </summary>
public class UmlStateMachine : ObservableObject
{
    private string _name = "Allapotgep";
    private string _contextClassId = "";
    private bool _orthogonalTransitions = true;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => _name; set => Set(ref _name, value); }

    /// <summary>Annak az osztálynak az azonosítója, amelynek a viselkedését leírja (üres: nincs).</summary>
    public string ContextClassId { get => _contextClassId; set => Set(ref _contextClassId, value); }

    /// <summary>Derékszögű (igaz) vagy egyenes (hamis) vonalakkal rajzoljuk-e az átmeneteket.</summary>
    public bool OrthogonalTransitions { get => _orthogonalTransitions; set => Set(ref _orthogonalTransitions, value); }

    public ObservableCollection<UmlState> States { get; set; } = new();
    public ObservableCollection<UmlTransition> Transitions { get; set; } = new();

    public UmlState? FindState(string? id) =>
        string.IsNullOrEmpty(id) ? null : States.FirstOrDefault(s => s.Id == id);

    public IEnumerable<UmlTransition> Outgoing(UmlState s) => Transitions.Where(t => t.SourceId == s.Id);

    public IEnumerable<UmlTransition> Incoming(UmlState s) => Transitions.Where(t => t.TargetId == s.Id);

    // ------------------------------------------------------------------ hierarchia

    public UmlState? ParentOf(UmlState s) => FindState(s.ParentId);

    /// <summary>A megadott szülő közvetlen alállapotai (üres/null szülő: a legfelső szint).</summary>
    public IEnumerable<UmlState> ChildrenOf(UmlState? parent)
    {
        // A legfelső szinthez tartozik az is, akinek a szülője (már) nem létezik.
        if (parent == null) return States.Where(s => FindState(s.ParentId) == null);
        return States.Where(s => s.ParentId == parent.Id);
    }

    /// <summary>Összetett-e az állapot (normál állapot, amelynek alállapotai vagy több régiója van).</summary>
    public bool IsComposite(UmlState s) =>
        s.Kind == StateKind.State && (s.RegionCount > 1 || States.Any(x => x.ParentId == s.Id));

    /// <summary>Az állapot régiójának indexe a szülőjében (a szülő régiószámára korlátozva).</summary>
    public int RegionOf(UmlState s)
    {
        var parent = ParentOf(s);
        return parent == null ? 0 : Math.Clamp(s.RegionIndex, 0, Math.Max(1, parent.RegionCount) - 1);
    }

    /// <summary>Az összetett állapot adott régiójának közvetlen elemei.</summary>
    public IEnumerable<UmlState> ChildrenOf(UmlState parent, int region) =>
        States.Where(s => s.ParentId == parent.Id && RegionOf(s) == region);

    /// <summary>Belépési/kilépési pont: az összetett állapot határán ül, nem tartozik egyik régióhoz sem.</summary>
    public static bool IsConnectionPoint(UmlState s) => s.Kind is StateKind.EntryPoint or StateKind.ExitPoint;

    /// <summary>A szülők listája a közvetlen szülőtől felfelé.</summary>
    public IEnumerable<UmlState> Ancestors(UmlState s)
    {
        var visited = new HashSet<string> { s.Id };
        for (var p = ParentOf(s); p != null && visited.Add(p.Id); p = ParentOf(p))
            yield return p;
    }

    /// <summary>Igaz, ha <paramref name="ancestor"/> a <paramref name="state"/> (valódi) őse.</summary>
    public bool IsAncestor(UmlState ancestor, UmlState state) => Ancestors(state).Any(a => a.Id == ancestor.Id);

    /// <summary>Az összes (közvetett) alállapot.</summary>
    public IEnumerable<UmlState> Descendants(UmlState s)
    {
        var result = new List<UmlState>();
        var queue = new Queue<UmlState>(States.Where(x => x.ParentId == s.Id));
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (result.Contains(current) || ReferenceEquals(current, s)) continue;
            result.Add(current);
            foreach (var child in States.Where(x => x.ParentId == current.Id)) queue.Enqueue(child);
        }
        return result;
    }

    public int Depth(UmlState s) => Ancestors(s).Count();

    /// <summary>Törli az állapotot az alállapotaival és a hozzájuk kapcsolódó átmenetekkel együtt.</summary>
    public void RemoveState(UmlState s)
    {
        var removed = Descendants(s).Append(s).ToList();
        var ids = removed.Select(x => x.Id).ToHashSet();
        foreach (var t in Transitions.Where(t => ids.Contains(t.SourceId) || ids.Contains(t.TargetId)).ToList())
            Transitions.Remove(t);
        foreach (var x in removed)
            States.Remove(x);
    }

    public string CreateUniqueStateName(string baseName)
    {
        int i = 1;
        while (States.Any(s => s.Name == baseName + i)) i++;
        return baseName + i;
    }
}
