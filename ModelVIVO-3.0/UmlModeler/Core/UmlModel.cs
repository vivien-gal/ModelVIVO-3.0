using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace UmlModeler.Core;

/// <summary>
/// Alaposztály, amely a tulajdonságok változásáról értesíti a felületet (INotifyPropertyChanged).
/// </summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }
}

/// <summary>UML láthatóság (+ public, - private, # protected, ~ internal/package).</summary>
public enum UmlVisibility { Public, Private, Protected, Internal }

/// <summary>Az osztálydiagram elemeinek fajtái.</summary>
public enum ClassKind { Class, AbstractClass, Interface, Enumeration }

/// <summary>Az osztályok közötti kapcsolatok fajtái.</summary>
public enum RelationshipKind { Association, Generalization, Realization, Aggregation, Composition, Dependency }

/// <summary>Osztály attribútuma (felsorolásnál: literál).</summary>
public class UmlAttribute : ObservableObject
{
    private string _name = "ujAttributum";
    private string _type = "string";
    private UmlVisibility _visibility = UmlVisibility.Private;
    private bool _isStatic;
    private string _defaultValue = "";

    public string Name { get => _name; set => Set(ref _name, value); }
    public string Type { get => _type; set => Set(ref _type, value); }
    public UmlVisibility Visibility { get => _visibility; set => Set(ref _visibility, value); }
    public bool IsStatic { get => _isStatic; set => Set(ref _isStatic, value); }
    public string DefaultValue { get => _defaultValue; set => Set(ref _defaultValue, value); }
}

/// <summary>Osztály művelete (metódusa).</summary>
public class UmlOperation : ObservableObject
{
    private string _name = "UjMuvelet";
    private string _returnType = "void";
    private string _parameters = "";
    private UmlVisibility _visibility = UmlVisibility.Public;
    private bool _isStatic;
    private bool _isAbstract;

    public string Name { get => _name; set => Set(ref _name, value); }
    public string ReturnType { get => _returnType; set => Set(ref _returnType, value); }

    /// <summary>Paraméterlista C# szintaxissal, pl. "int x, string nev".</summary>
    public string Parameters { get => _parameters; set => Set(ref _parameters, value); }

    public UmlVisibility Visibility { get => _visibility; set => Set(ref _visibility, value); }
    public bool IsStatic { get => _isStatic; set => Set(ref _isStatic, value); }
    public bool IsAbstract { get => _isAbstract; set => Set(ref _isAbstract, value); }
}

/// <summary>Osztály, absztrakt osztály, interfész vagy felsorolás a diagramon.</summary>
public class UmlClass : ObservableObject
{
    private string _name = "Osztaly";
    private ClassKind _kind = ClassKind.Class;
    private string _documentation = "";
    private double _x;
    private double _y;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => _name; set => Set(ref _name, value); }
    public ClassKind Kind { get => _kind; set => Set(ref _kind, value); }
    public string Documentation { get => _documentation; set => Set(ref _documentation, value); }

    /// <summary>Bal felső sarok helye a diagramon.</summary>
    public double X { get => _x; set => Set(ref _x, value); }
    public double Y { get => _y; set => Set(ref _y, value); }

    public ObservableCollection<UmlAttribute> Attributes { get; set; } = new();
    public ObservableCollection<UmlOperation> Operations { get; set; } = new();
}

/// <summary>
/// Kapcsolat két osztály között. Irány: Source → Target.
/// Öröklés: gyermek → ős; megvalósítás: osztály → interfész;
/// aggregáció/kompozíció: egész → rész; függőség: használó → használt.
/// </summary>
public class UmlRelationship : ObservableObject
{
    private string _sourceId = "";
    private string _targetId = "";
    private RelationshipKind _kind = RelationshipKind.Association;
    private string _name = "";
    private string _sourceMultiplicity = "";
    private string _targetMultiplicity = "";
    private bool _isBidirectional;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SourceId { get => _sourceId; set => Set(ref _sourceId, value); }
    public string TargetId { get => _targetId; set => Set(ref _targetId, value); }
    public RelationshipKind Kind { get => _kind; set => Set(ref _kind, value); }
    public string Name { get => _name; set => Set(ref _name, value); }
    public string SourceMultiplicity { get => _sourceMultiplicity; set => Set(ref _sourceMultiplicity, value); }
    public string TargetMultiplicity { get => _targetMultiplicity; set => Set(ref _targetMultiplicity, value); }

    /// <summary>Asszociációnál: mindkét irányban navigálható-e (A ⟷ B). Hamis: csak forrás → cél.</summary>
    public bool IsBidirectional { get => _isBidirectional; set => Set(ref _isBidirectional, value); }
}

/// <summary>
/// A teljes modell. A <see cref="Changed"/> esemény a modell BÁRMELY részének
/// változásakor jelez (ezt használja a diagram újrarajzolása és a visszavonás).
/// </summary>
public class UmlModel : ObservableObject
{
    private string _name = "UjModell";
    private readonly HashSet<object> _hooked = new(ReferenceEqualityComparer.Instance);

    public string Name { get => _name; set => Set(ref _name, value); }
    public ObservableCollection<UmlClass> Classes { get; set; } = new();
    public ObservableCollection<UmlRelationship> Relationships { get; set; } = new();
    public ObservableCollection<UmlStateMachine> StateMachines { get; set; } = new();
    public ObservableCollection<UmlSequenceDiagram> SequenceDiagrams { get; set; } = new();
    public ObservableCollection<UmlActivity> Activities { get; set; } = new();

    /// <summary>A modell bármely részének változásakor hívódik.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Feliratkozik a modell összes elemének változásaira. Többször is hívható
    /// (a már figyelt elemeket kihagyja). Betöltés/létrehozás után kell hívni.
    /// </summary>
    public void HookEvents()
    {
        HookItem(this);
        HookCollection(Classes);
        HookCollection(Relationships);
        HookCollection(StateMachines);
        HookCollection(SequenceDiagrams);
        HookCollection(Activities);
    }

    private void HookItem(object item)
    {
        if (!_hooked.Add(item)) return;
        if (item is INotifyPropertyChanged npc)
            npc.PropertyChanged += (_, _) => RaiseChanged();
        if (item is UmlClass c)
        {
            HookCollection(c.Attributes);
            HookCollection(c.Operations);
        }
        if (item is UmlStateMachine m)
        {
            HookCollection(m.States);
            HookCollection(m.Transitions);
        }
        if (item is UmlSequenceDiagram d)
        {
            HookCollection(d.Lifelines);
            HookCollection(d.Messages);
            HookCollection(d.Fragments);
        }
        if (item is UmlFragment f)
            HookCollection(f.Operands);
        if (item is UmlActivity a)
        {
            HookCollection(a.Nodes);
            HookCollection(a.Flows);
            HookCollection(a.Partitions);
        }
    }

    private void HookCollection(INotifyCollectionChanged collection)
    {
        if (!_hooked.Add(collection)) return;
        collection.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null)
                foreach (var newItem in e.NewItems)
                    if (newItem != null) HookItem(newItem);
            RaiseChanged();
        };
        foreach (var existing in (IEnumerable)collection)
            if (existing != null) HookItem(existing);
    }

    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public UmlClass? FindClass(string? id) => id == null ? null : Classes.FirstOrDefault(c => c.Id == id);

    public UmlRelationship? FindRelationship(string? id) =>
        id == null ? null : Relationships.FirstOrDefault(r => r.Id == id);

    public UmlStateMachine? FindStateMachine(string? id) =>
        id == null ? null : StateMachines.FirstOrDefault(m => m.Id == id);

    /// <summary>Megkeresi, melyik állapotgéphez tartozik egy állapot, átmenet vagy állapotgép.</summary>
    public UmlStateMachine? FindOwnerMachine(object? element) => element switch
    {
        UmlStateMachine m => StateMachines.Contains(m) ? m : null,
        UmlState s => StateMachines.FirstOrDefault(m => m.States.Contains(s)),
        UmlTransition t => StateMachines.FirstOrDefault(m => m.Transitions.Contains(t)),
        _ => null
    };

    /// <summary>Törli az osztályt a hozzá tartozó kapcsolatokkal együtt.</summary>
    public void RemoveClass(UmlClass c)
    {
        foreach (var r in Relationships.Where(r => r.SourceId == c.Id || r.TargetId == c.Id).ToList())
            Relationships.Remove(r);
        foreach (var m in StateMachines.Where(m => m.ContextClassId == c.Id))
            m.ContextClassId = "";
        foreach (var l in SequenceDiagrams.SelectMany(d => d.Lifelines).Where(l => l.ClassId == c.Id))
            l.ClassId = "";
        foreach (var a in Activities.Where(a => a.ContextClassId == c.Id))
            a.ContextClassId = "";
        Classes.Remove(c);
    }

    public UmlSequenceDiagram? FindSequenceDiagram(string? id) =>
        id == null ? null : SequenceDiagrams.FirstOrDefault(d => d.Id == id);

    /// <summary>Megkeresi, melyik szekvenciadiagramhoz tartozik egy életvonal, üzenet, fragmens vagy diagram.</summary>
    public UmlSequenceDiagram? FindOwnerSequence(object? element) => element switch
    {
        UmlSequenceDiagram d => SequenceDiagrams.Contains(d) ? d : null,
        UmlLifeline l => SequenceDiagrams.FirstOrDefault(d => d.Lifelines.Contains(l)),
        UmlMessage msg => SequenceDiagrams.FirstOrDefault(d => d.Messages.Contains(msg)),
        UmlFragment f => SequenceDiagrams.FirstOrDefault(d => d.Fragments.Contains(f)),
        _ => null
    };

    public UmlActivity? FindActivity(string? id) =>
        id == null ? null : Activities.FirstOrDefault(a => a.Id == id);

    /// <summary>Megkeresi, melyik aktivitáshoz tartozik egy csomópont, folyam, partíció vagy aktivitás.</summary>
    public UmlActivity? FindOwnerActivity(object? element) => element switch
    {
        UmlActivity a => Activities.Contains(a) ? a : null,
        UmlActivityNode n => Activities.FirstOrDefault(a => a.Nodes.Contains(n)),
        UmlActivityFlow f => Activities.FirstOrDefault(a => a.Flows.Contains(f)),
        UmlPartition p => Activities.FirstOrDefault(a => a.Partitions.Contains(p)),
        _ => null
    };

    public string CreateUniqueActivityName(string baseName)
    {
        if (Activities.All(a => a.Name != baseName)) return baseName;
        int i = 1;
        while (Activities.Any(a => a.Name == baseName + i)) i++;
        return baseName + i;
    }

    public string CreateUniqueSequenceName(string baseName)
    {
        if (SequenceDiagrams.All(d => d.Name != baseName)) return baseName;
        int i = 1;
        while (SequenceDiagrams.Any(d => d.Name == baseName + i)) i++;
        return baseName + i;
    }

    /// <summary>Az osztály saját és örökölt (ősosztály, interfész) műveletei.</summary>
    public IEnumerable<UmlOperation> AllOperations(UmlClass c)
    {
        var visited = new HashSet<string>();
        var stack = new Stack<UmlClass>();
        stack.Push(c);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!visited.Add(current.Id)) continue;
            foreach (var o in current.Operations) yield return o;
            foreach (var parent in Targets(current, RelationshipKind.Generalization)) stack.Push(parent);
            foreach (var iface in Targets(current, RelationshipKind.Realization)) stack.Push(iface);
        }
    }

    public string CreateUniqueStateMachineName(string baseName)
    {
        if (StateMachines.All(m => m.Name != baseName) && Classes.All(c => c.Name != baseName)) return baseName;
        int i = 1;
        while (StateMachines.Any(m => m.Name == baseName + i) || Classes.Any(c => c.Name == baseName + i)) i++;
        return baseName + i;
    }

    public string CreateUniqueClassName(string baseName)
    {
        int i = 1;
        while (Classes.Any(c => c.Name == baseName + i)) i++;
        return baseName + i;
    }

    /// <summary>Az adott osztályból kiinduló, adott fajtájú kapcsolatok célosztályai.</summary>
    public IEnumerable<UmlClass> Targets(UmlClass source, RelationshipKind kind) =>
        Relationships.Where(r => r.SourceId == source.Id && r.Kind == kind)
                     .Select(r => FindClass(r.TargetId))
                     .Where(c => c != null)
                     .Select(c => c!);
}
