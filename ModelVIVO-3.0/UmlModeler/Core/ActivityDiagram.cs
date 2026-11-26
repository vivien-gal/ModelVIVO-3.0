using System.Collections.ObjectModel;

namespace UmlModeler.Core;

/// <summary>Az aktivitásdiagram csomópontjainak fajtái.</summary>
public enum ActivityNodeKind { Initial, Action, Object, Decision, Merge, Fork, Join, Final, FlowFinal, SendSignal, AcceptEvent, TimeEvent }

/// <summary>A folyam fajtája: vezérlési (a végrehajtás sorrendje) vagy objektumfolyam (adat/objektum áramlása).</summary>
public enum ActivityFlowKind { Control, Object }

/// <summary>Csomópont az aktivitásdiagramon (akció, vezérlési csomópont vagy objektumcsomópont).</summary>
public class UmlActivityNode : ObservableObject
{
    private string _name = "Akcio";
    private ActivityNodeKind _kind = ActivityNodeKind.Action;
    private double _x;
    private double _y;
    private bool _isVertical;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Fork/join esetén: függőleges (igaz) vagy vízszintes (hamis) a sáv.</summary>
    public bool IsVertical { get => _isVertical; set => Set(ref _isVertical, value); }

    /// <summary>Akciónál a tevékenység leírása (pl. „Kurzus kiválasztása”), szóközökkel is.</summary>
    public string Name { get => _name; set => Set(ref _name, value); }

    public ActivityNodeKind Kind { get => _kind; set => Set(ref _kind, value); }
    public double X { get => _x; set => Set(ref _x, value); }
    public double Y { get => _y; set => Set(ref _y, value); }
}

/// <summary>Vezérlési (vagy objektum-) folyam két csomópont között.</summary>
public class UmlActivityFlow : ObservableObject
{
    private string _sourceId = "";
    private string _targetId = "";
    private string _guard = "";
    private string _name = "";
    private ActivityFlowKind _kind = ActivityFlowKind.Control;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Vezérlési vagy objektumfolyam (objektumcsomóponthoz kapcsolódva objektumfolyam).</summary>
    public ActivityFlowKind Kind { get => _kind; set => Set(ref _kind, value); }

    public string SourceId { get => _sourceId; set => Set(ref _sourceId, value); }
    public string TargetId { get => _targetId; set => Set(ref _targetId, value); }

    /// <summary>Őrfeltétel, főleg döntési csomópontból induló folyamoknál (pl. „van szabad hely”).</summary>
    public string Guard { get => _guard; set => Set(ref _guard, value); }

    public string Name { get => _name; set => Set(ref _name, value); }
}

/// <summary>
/// Partíció (úszósáv): függőleges oszlop, amely egy szereplőt vagy szervezeti egységet jelöl.
/// A sávok balról jobbra a gyűjtemény sorrendjében követik egymást; egy csomópont abba a sávba
/// tartozik, amelybe a középpontja esik.
/// </summary>
public class UmlPartition : ObservableObject
{
    private string _name = "Sav";
    private double _width = 240;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => _name; set => Set(ref _name, value); }
    public double Width { get => _width; set => Set(ref _width, Math.Max(80, value)); }
}

/// <summary>Aktivitás (aktivitásdiagram): csomópontok, folyamok és partíciók.</summary>
public class UmlActivity : ObservableObject
{
    /// <summary>Az első partíció bal széle a diagramon.</summary>
    public const double PartitionsLeft = 20;

    private string _name = "Aktivitas";
    private string _contextClassId = "";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => _name; set => Set(ref _name, value); }

    /// <summary>Az osztály, amelynek egy műveletét vagy viselkedését írja le (üres: nincs).</summary>
    public string ContextClassId { get => _contextClassId; set => Set(ref _contextClassId, value); }

    public ObservableCollection<UmlActivityNode> Nodes { get; set; } = new();
    public ObservableCollection<UmlActivityFlow> Flows { get; set; } = new();
    public ObservableCollection<UmlPartition> Partitions { get; set; } = new();

    public UmlActivityNode? FindNode(string? id) => id == null ? null : Nodes.FirstOrDefault(n => n.Id == id);

    public IEnumerable<UmlActivityFlow> Outgoing(UmlActivityNode n) => Flows.Where(f => f.SourceId == n.Id);

    public IEnumerable<UmlActivityFlow> Incoming(UmlActivityNode n) => Flows.Where(f => f.TargetId == n.Id);

    /// <summary>A partíció bal széle (a sávok egymás mellett, sorrendben).</summary>
    public double PartitionLeft(UmlPartition p)
    {
        double x = PartitionsLeft;
        foreach (var other in Partitions)
        {
            if (ReferenceEquals(other, p)) return x;
            x += other.Width;
        }
        return x;
    }

    /// <summary>Melyik sávba esik a megadott vízszintes koordináta (null, ha egyikbe sem).</summary>
    public UmlPartition? PartitionAt(double x)
    {
        double left = PartitionsLeft;
        foreach (var p in Partitions)
        {
            if (x >= left && x < left + p.Width) return p;
            left += p.Width;
        }
        return null;
    }

    public void RemoveNode(UmlActivityNode n)
    {
        foreach (var f in Flows.Where(f => f.SourceId == n.Id || f.TargetId == n.Id).ToList())
            Flows.Remove(f);
        Nodes.Remove(n);
    }

    public string CreateUniqueNodeName(string baseName)
    {
        int i = 1;
        while (Nodes.Any(n => n.Name == baseName + i)) i++;
        return baseName + i;
    }

    public string CreateUniquePartitionName(string baseName)
    {
        int i = 1;
        while (Partitions.Any(p => p.Name == baseName + i)) i++;
        return baseName + i;
    }
}
