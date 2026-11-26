using UmlModeler.Core;

namespace UmlModeler.Services;

public enum IssueSeverity { Error, Warning }

/// <summary>Egy ellenőrzési (audit) találat.</summary>
public class ValidationIssue
{
    public ValidationIssue(IssueSeverity severity, string message, object? element)
    {
        Severity = severity;
        Message = message;
        Element = element;
    }

    public IssueSeverity Severity { get; }
    public string Message { get; }

    /// <summary>Az érintett osztály vagy kapcsolat (dupla kattintásra kijelölhető).</summary>
    public object? Element { get; }

    public override string ToString() => (Severity == IssueSeverity.Error ? "[HIBA]  " : "[FIGY.]  ") + Message;
}

/// <summary>
/// A modell konzisztencia-ellenőrzése (a Modelio „Audit” funkciójának megfelelője).
/// Elsősorban azt nézi, hogy a modellből érvényes C# kód generálható-e.
/// </summary>
public static class ModelValidator
{
    public static List<ValidationIssue> Validate(UmlModel model)
    {
        var issues = new List<ValidationIssue>();

        void Error(string msg, object? el) => issues.Add(new ValidationIssue(IssueSeverity.Error, msg, el));
        void Warn(string msg, object? el) => issues.Add(new ValidationIssue(IssueSeverity.Warning, msg, el));

        // 1. Osztálynevek
        foreach (var c in model.Classes)
        {
            if (!CSharpNames.IsValidIdentifier(c.Name))
                Error($"„{c.Name}” nem érvényes C# osztálynév.", c);
        }
        foreach (var group in model.Classes.GroupBy(c => c.Name).Where(g => g.Count() > 1))
            Error($"A(z) „{group.Key}” név {group.Count()} elemnél is szerepel.", group.First());

        // 2. Tagok
        foreach (var c in model.Classes)
        {
            if (c.Kind == ClassKind.Interface && c.Attributes.Count > 0)
                Error($"{c.Name}: interfésznek nem lehet attribútuma ({string.Join(", ", c.Attributes.Select(a => a.Name))}) – helyette műveletet (pl. lekérdező metódust) adj meg.", c);

            foreach (var a in c.Attributes)
            {
                if (!CSharpNames.IsValidIdentifier(a.Name))
                    Error($"{c.Name}: „{a.Name}” nem érvényes attribútumnév.", c);
                if (c.Kind is ClassKind.Enumeration or ClassKind.Interface) continue;

                var typeError = TypeChecker.Check(a.Type, model, allowVoid: false);
                if (typeError != null)
                    Error($"{c.Name}.{a.Name}: {typeError}.", c);
                else if (TypeChecker.CheckDefaultValue(a.Type, a.DefaultValue, model) is { } valueError)
                    Error($"{c.Name}.{a.Name}: {valueError}.", c);
            }
            foreach (var group in c.Attributes.GroupBy(a => a.Name).Where(g => g.Count() > 1))
                Error($"{c.Name}: a(z) „{group.Key}” attribútum többször szerepel.", c);

            foreach (var o in c.Operations)
            {
                if (!CSharpNames.IsValidIdentifier(o.Name))
                    Error($"{c.Name}: „{o.Name}” nem érvényes műveletnév.", c);
                if (c.Kind != ClassKind.Enumeration)
                {
                    if (!string.IsNullOrWhiteSpace(o.ReturnType) && TypeChecker.Check(o.ReturnType, model, allowVoid: true) is { } returnError)
                        Error($"{c.Name}.{o.Name}(): visszatérési típus – {returnError}.", c);
                    foreach (var paramError in TypeChecker.CheckParameters(o.Parameters, model))
                        Error($"{c.Name}.{o.Name}(): {paramError}.", c);
                    if (c.Kind == ClassKind.Interface && o.Visibility != UmlVisibility.Public)
                        Warn($"{c.Name}.{o.Name}(): interfész műveletei mindig nyilvánosak (public).", c);
                    if (c.Kind == ClassKind.Interface && o.IsStatic)
                        Warn($"{c.Name}.{o.Name}(): statikus művelet interfészben nem generálódik.", c);
                }
                if (o.Name == c.Name)
                    Warn($"{c.Name}: a(z) „{o.Name}” művelet neve megegyezik az osztályéval (konstruktor?).", c);
                if (o.IsAbstract && c.Kind == ClassKind.Class)
                    Warn($"{c.Name}.{o.Name}: absztrakt művelet nem absztrakt osztályban (törzzsel generálódik).", c);
            }

            if (c.Kind == ClassKind.Enumeration && c.Operations.Count > 0)
                Warn($"{c.Name}: a felsorolás műveletei nem kerülnek a generált kódba.", c);
            if (c.Kind == ClassKind.Enumeration && c.Attributes.Count == 0)
                Warn($"{c.Name}: a felsorolásnak nincs literálja.", c);
        }

        // 3. Kapcsolatok
        foreach (var r in model.Relationships)
        {
            var s = model.FindClass(r.SourceId);
            var t = model.FindClass(r.TargetId);
            if (s == null || t == null)
            {
                Error("Kapcsolat hiányzó végponttal.", r);
                continue;
            }
            if (s.Id == t.Id && r.Kind is RelationshipKind.Generalization or RelationshipKind.Realization)
            {
                Error($"{s.Name}: önmagától nem örökölhet és önmagát nem valósíthatja meg.", r);
                continue;
            }

            // Multiplicitások
            foreach (var (label, value) in new[] { ("forrásoldali", r.SourceMultiplicity), ("céloldali", r.TargetMultiplicity) })
            {
                if (Multiplicity.Error(value) is { } multiplicityError)
                    Error($"{s.Name} → {t.Name}: {label} {multiplicityError}.", r);
            }
            if (r.Kind is RelationshipKind.Generalization or RelationshipKind.Realization or RelationshipKind.Dependency &&
                (!string.IsNullOrWhiteSpace(r.SourceMultiplicity) || !string.IsNullOrWhiteSpace(r.TargetMultiplicity)))
                Warn($"{s.Name} → {t.Name}: {UmlFormat.KindName(r.Kind).ToLowerInvariant()} kapcsolatnak nincs multiplicitása.", r);
            if (r.Kind == RelationshipKind.Composition && !string.IsNullOrWhiteSpace(r.SourceMultiplicity) &&
                Multiplicity.Error(r.SourceMultiplicity) == null && (Multiplicity.Upper(r.SourceMultiplicity) ?? long.MaxValue) > 1)
                Error($"{s.Name} → {t.Name}: kompozíciónál az egész oldali multiplicitás legfeljebb 1 lehet (egy rész csak egy egészhez tartozhat).", r);
            if (r.IsBidirectional && r.Kind != RelationshipKind.Association)
                Warn($"{s.Name} → {t.Name}: a kétirányúság csak asszociációnál értelmezett.", r);

            switch (r.Kind)
            {
                case RelationshipKind.Generalization:
                    if (s.Kind == ClassKind.Enumeration || t.Kind == ClassKind.Enumeration)
                        Error($"{s.Name} → {t.Name}: felsorolás nem vehet részt öröklésben.", r);
                    else if (s.Kind == ClassKind.Interface && t.Kind != ClassKind.Interface)
                        Error($"{s.Name} → {t.Name}: interfész nem örökölhet osztálytól.", r);
                    else if (s.Kind != ClassKind.Interface && t.Kind == ClassKind.Interface)
                        Warn($"{s.Name} → {t.Name}: interfészhez megvalósítás (realizáció) kapcsolatot használj.", r);
                    break;
                case RelationshipKind.Realization:
                    if (t.Kind != ClassKind.Interface)
                        Error($"{s.Name} → {t.Name}: megvalósítás célja csak interfész lehet.", r);
                    if (s.Kind == ClassKind.Interface || s.Kind == ClassKind.Enumeration)
                        Error($"{s.Name} → {t.Name}: csak osztály valósíthat meg interfészt.", r);
                    break;
            }
            if (!string.IsNullOrWhiteSpace(r.Name) && !CSharpNames.IsValidIdentifier(r.Name) &&
                r.Kind is RelationshipKind.Association or RelationshipKind.Aggregation or RelationshipKind.Composition)
                Warn($"{s.Name} → {t.Name}: a(z) „{r.Name}” kapcsolatnév nem érvényes mezőnév, alapértelmezett nevet kap.", r);
        }

        // 4. Többszörös öröklés (C#-ban tilos)
        foreach (var c in model.Classes.Where(c => c.Kind is ClassKind.Class or ClassKind.AbstractClass))
        {
            var parents = model.Targets(c, RelationshipKind.Generalization)
                               .Where(p => p.Kind != ClassKind.Interface).ToList();
            if (parents.Count > 1)
                Error($"{c.Name}: több ősosztály ({string.Join(", ", parents.Select(p => p.Name))}) – C#-ban nincs többszörös öröklés.", c);
        }

        // 5. Öröklési kör
        foreach (var c in model.Classes)
        {
            if (IsInInheritanceCycle(model, c))
                Error($"{c.Name}: öröklési körben szerepel.", c);
        }

        // 6. Állapotgépek
        foreach (var m in model.StateMachines)
            ValidateStateMachine(model, m, Error, Warn);

        // 7. Szekvenciadiagramok
        foreach (var d in model.SequenceDiagrams)
            ValidateSequence(model, d, Error, Warn);

        // 8. Aktivitásdiagramok
        foreach (var a in model.Activities)
            ValidateActivity(model, a, Error, Warn);

        return issues;
    }

    private static void ValidateActivity(UmlModel model, UmlActivity a,
        Action<string, object?> error, Action<string, object?> warn)
    {
        var p = $"[{a.Name}] ";

        if (string.IsNullOrWhiteSpace(a.Name))
            warn($"{p}az aktivitásnak nincs neve.", a);
        if (model.Activities.Count(x => x.Name == a.Name) > 1)
            warn($"{p}több aktivitás is ezt a nevet viseli.", a);
        if (a.Nodes.Count == 0)
        {
            warn($"{p}az aktivitásdiagram üres.", a);
            return;
        }

        var initials = a.Nodes.Where(n => n.Kind == ActivityNodeKind.Initial).ToList();
        // Bemenet nélküli jelfogadás / időesemény is elindíthatja a folyamatot.
        var eventStarts = a.Nodes.Where(n => n.Kind is ActivityNodeKind.AcceptEvent or ActivityNodeKind.TimeEvent && !a.Incoming(n).Any()).ToList();
        if (initials.Count == 0 && eventStarts.Count == 0)
            warn($"{p}nincs kezdőcsomópont (és bemenet nélküli eseményfogadás sem).", a);
        else if (initials.Count > 1)
            warn($"{p}több kezdőcsomópont van ({initials.Count} db) – ez párhuzamos indulást jelent.", initials[1]);
        if (!a.Nodes.Any(n => n.Kind is ActivityNodeKind.Final or ActivityNodeKind.FlowFinal))
            warn($"{p}nincs végcsomópont.", a);

        foreach (var n in a.Nodes)
        {
            var incoming = a.Incoming(n).ToList();
            var outgoing = a.Outgoing(n).ToList();
            var name = string.IsNullOrWhiteSpace(n.Name) ? "(névtelen)" : n.Name;

            switch (n.Kind)
            {
                case ActivityNodeKind.Initial:
                    if (incoming.Count > 0) error($"{p}a kezdőcsomópontba nem vezethet folyam.", n);
                    if (outgoing.Count != 1) error($"{p}a kezdőcsomópontból pontosan egy folyamnak kell indulnia (most {outgoing.Count}).", n);
                    break;
                case ActivityNodeKind.Final:
                case ActivityNodeKind.FlowFinal:
                    if (outgoing.Count > 0) error($"{p}a(z) {name} végcsomópontból nem indulhat folyam.", n);
                    if (incoming.Count == 0) warn($"{p}a(z) {name} végcsomópontba nem vezet folyam.", n);
                    break;
                case ActivityNodeKind.Decision:
                    if (incoming.Count != 1) warn($"{p}a(z) {name} döntésbe pontosan egy folyam vezessen (most {incoming.Count}).", n);
                    if (outgoing.Count < 2) warn($"{p}a(z) {name} döntésnek legalább két kimenő ága legyen.", n);
                    if (outgoing.Count(f => string.IsNullOrWhiteSpace(f.Guard)) > 1)
                        warn($"{p}a(z) {name} döntés több ágán nincs feltétel.", n);
                    else if (outgoing.Count >= 2 && outgoing.Any(f => string.IsNullOrWhiteSpace(f.Guard)))
                        warn($"{p}a(z) {name} döntés egyik ágán nincs feltétel (írd be: else).", n);
                    break;
                case ActivityNodeKind.Merge:
                    if (incoming.Count < 2) warn($"{p}a(z) {name} összevonásba legalább két folyam vezessen.", n);
                    if (outgoing.Count != 1) warn($"{p}a(z) {name} összevonásból pontosan egy folyam induljon.", n);
                    break;
                case ActivityNodeKind.Fork:
                    if (incoming.Count != 1) warn($"{p}a(z) {name} elágaztatásba pontosan egy folyam vezessen.", n);
                    if (outgoing.Count < 2) warn($"{p}a(z) {name} elágaztatásból legalább két folyam induljon.", n);
                    break;
                case ActivityNodeKind.Join:
                    if (incoming.Count < 2) warn($"{p}a(z) {name} szinkronizációba legalább két folyam vezessen.", n);
                    if (outgoing.Count != 1) warn($"{p}a(z) {name} szinkronizációból pontosan egy folyam induljon.", n);
                    break;
                case ActivityNodeKind.AcceptEvent:
                case ActivityNodeKind.TimeEvent:
                    if (string.IsNullOrWhiteSpace(n.Name)) warn($"{p}névtelen {UmlFormat.KindName(n.Kind).ToLowerInvariant()} (add meg az eseményt).", n);
                    if (outgoing.Count == 0) warn($"{p}a(z) „{name}” eseményfogadásból nem indul folyam.", n);
                    if (outgoing.Count > 1) warn($"{p}a(z) „{name}” eseményfogadásból több folyam indul – párhuzamossághoz fork-ot használj.", n);
                    break;
                case ActivityNodeKind.SendSignal:
                    if (string.IsNullOrWhiteSpace(n.Name)) warn($"{p}névtelen jelküldés (add meg a küldött jelet).", n);
                    if (incoming.Count == 0) warn($"{p}a(z) „{name}” jelküldésbe nem vezet folyam.", n);
                    if (outgoing.Count == 0) warn($"{p}a(z) „{name}” jelküldésből nem indul folyam (zsákutca).", n);
                    break;
                default:
                    if (string.IsNullOrWhiteSpace(n.Name)) warn($"{p}névtelen {UmlFormat.KindName(n.Kind).ToLowerInvariant()}.", n);
                    if (incoming.Count == 0) warn($"{p}a(z) „{name}” csomópontba nem vezet folyam.", n);
                    if (outgoing.Count == 0) warn($"{p}a(z) „{name}” csomópontból nem indul folyam (zsákutca).", n);
                    if (n.Kind == ActivityNodeKind.Action && outgoing.Count > 1)
                        warn($"{p}a(z) „{name}” akcióból több folyam indul – elágazáshoz döntést, párhuzamossághoz fork-ot használj.", n);
                    break;
            }
        }

        foreach (var f in a.Flows)
        {
            var source = a.FindNode(f.SourceId);
            var target = a.FindNode(f.TargetId);
            if (source == null || target == null)
                error($"{p}folyam hiányzó végponttal.", f);
            else
            {
                if (!string.IsNullOrWhiteSpace(f.Guard) && source.Kind is not (ActivityNodeKind.Decision or ActivityNodeKind.Fork))
                    warn($"{p}{source.Name} → {target.Name}: feltétel csak döntésből induló ágon szokásos.", f);
                bool touchesObject = source.Kind == ActivityNodeKind.Object || target.Kind == ActivityNodeKind.Object;
                if (f.Kind == ActivityFlowKind.Object && !touchesObject)
                    warn($"{p}{source.Name} → {target.Name}: objektumfolyam objektumcsomóponthoz kapcsolódjon (különben vezérlési folyam).", f);
                if (f.Kind == ActivityFlowKind.Control && touchesObject)
                    error($"{p}{source.Name} → {target.Name}: objektumcsomóponthoz csak objektumfolyam kapcsolódhat.", f);
                if (source.Kind == ActivityNodeKind.Object && target.Kind == ActivityNodeKind.Object)
                    warn($"{p}{source.Name} → {target.Name}: két objektumcsomópont között általában egy akció áll.", f);
            }
        }

        // Elérhetőség a kezdőcsomópont(ok)ból és a bemenet nélküli eseményfogadásokból
        var starts = initials.Concat(eventStarts).ToList();
        if (starts.Count > 0)
        {
            var reached = new HashSet<string>(starts.Select(n => n.Id));
            var queue = new Queue<UmlActivityNode>(starts);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                foreach (var f in a.Outgoing(current))
                {
                    var next = a.FindNode(f.TargetId);
                    if (next != null && reached.Add(next.Id)) queue.Enqueue(next);
                }
            }
            foreach (var n in a.Nodes.Where(n => !reached.Contains(n.Id)))
                warn($"{p}a(z) „{n.Name}” csomópont a kezdőcsomópontból nem érhető el.", n);
        }
    }

    private static void ValidateSequence(UmlModel model, UmlSequenceDiagram d,
        Action<string, object?> error, Action<string, object?> warn)
    {
        var p = $"[{d.Name}] ";

        if (string.IsNullOrWhiteSpace(d.Name))
            warn($"{p}a szekvenciadiagramnak nincs neve.", d);
        if (model.SequenceDiagrams.Count(x => x.Name == d.Name) > 1)
            warn($"{p}több szekvenciadiagram is ezt a nevet viseli.", d);
        if (d.Lifelines.Count == 0)
        {
            warn($"{p}a diagramon nincs életvonal.", d);
            return;
        }

        foreach (var l in d.Lifelines)
        {
            if (string.IsNullOrWhiteSpace(l.Name) && model.FindClass(l.ClassId) == null)
                warn($"{p}névtelen és típus nélküli életvonal.", l);
        }

        var created = new HashSet<string>();
        var destroyed = new HashSet<string>();
        var openCalls = new List<(string Caller, string Callee)>();
        var seen = new HashSet<string>();

        for (int i = 0; i < d.Messages.Count; i++)
        {
            var m = d.Messages[i];
            var n = $"{i + 1}. üzenet";
            var source = d.FindLifeline(m.SourceId);
            var target = d.FindLifeline(m.TargetId);
            if (source == null || target == null)
            {
                error($"{p}{n}: hiányzó küldő vagy címzett.", m);
                continue;
            }

            if (destroyed.Contains(source.Id) || destroyed.Contains(target.Id))
                error($"{p}{n}: megszüntetett életvonal nem küldhet és nem fogadhat üzenetet.", m);

            switch (m.Kind)
            {
                case MessageKind.Synchronous:
                case MessageKind.Asynchronous:
                {
                    if (string.IsNullOrWhiteSpace(m.Name))
                        warn($"{p}{n}: az üzenetnek nincs neve.", m);
                    var cls = model.FindClass(target.ClassId);
                    if (cls != null && !string.IsNullOrWhiteSpace(m.Name) &&
                        model.AllOperations(cls).All(o => o.Name != m.Name.Trim()))
                        warn($"{p}{n}: a(z) {cls.Name} osztálynak nincs „{m.Name.Trim()}” művelete.", m);
                    if (m.Kind == MessageKind.Synchronous && source.Id != target.Id)
                        openCalls.Add((source.Id, target.Id));
                    break;
                }
                case MessageKind.Reply:
                {
                    int idx = openCalls.FindLastIndex(c => c.Caller == target.Id && c.Callee == source.Id);
                    if (idx < 0)
                        warn($"{p}{n}: a válaszhoz nem tartozik korábbi hívás {UmlFormat.Lifeline(target, model)} → {UmlFormat.Lifeline(source, model)} irányban.", m);
                    else
                        openCalls.RemoveAt(idx);
                    break;
                }
                case MessageKind.Create:
                    if (created.Contains(target.Id))
                        error($"{p}{n}: az életvonalat már létrehozták.", m);
                    if (seen.Contains(target.Id))
                        warn($"{p}{n}: a létrehozott életvonal már a létrehozása előtt is szerepelt.", m);
                    created.Add(target.Id);
                    break;
                case MessageKind.Destroy:
                    destroyed.Add(target.Id);
                    break;
            }
            seen.Add(source.Id);
            if (m.Kind != MessageKind.Create) seen.Add(target.Id);
        }

        foreach (var f in d.Fragments)
        {
            var range = d.RangeOf(f);
            if (range == null)
            {
                error($"{p}{UmlFormat.Keyword(f.Kind)} fragmens hiányzó első vagy utolsó üzenettel.", f);
                continue;
            }
            if (f.Kind is FragmentKind.Alt or FragmentKind.Opt or FragmentKind.Loop or FragmentKind.Break &&
                string.IsNullOrWhiteSpace(f.Condition))
                warn($"{p}a(z) {UmlFormat.Keyword(f.Kind)} fragmensnek nincs feltétele.", f);
            var keyword = UmlFormat.Keyword(f.Kind);
            foreach (var operand in f.Operands)
            {
                int idx = d.IndexOf(operand.StartMessageId);
                if (idx < 0)
                    error($"{p}a(z) {keyword} fragmens egyik régiójának nincs (létező) első üzenete.", f);
                else if (idx <= range.Value.Start || idx > range.Value.End)
                    error($"{p}a(z) {keyword} fragmens egyik régiója a kereten kívüli vagy az első üzenettel kezdődik.", f);
            }
            foreach (var group in f.Operands.Where(o => !string.IsNullOrEmpty(o.StartMessageId)).GroupBy(o => o.StartMessageId).Where(g => g.Count() > 1))
                error($"{p}a(z) {keyword} fragmens két régiója ugyanazzal az üzenettel kezdődik.", f);

            switch (f.Kind)
            {
                case FragmentKind.Alt when f.Operands.Count == 0:
                    warn($"{p}az alt fragmensnek csak egy régiója van (használj inkább opt-ot, vagy adj hozzá régiót).", f);
                    break;
                case FragmentKind.Par when f.Operands.Count == 0:
                    warn($"{p}a par fragmensnek legalább két régiója legyen (a párhuzamosan futó szakaszok).", f);
                    break;
                case FragmentKind.Opt or FragmentKind.Loop or FragmentKind.Break or FragmentKind.Critical when f.Operands.Count > 0:
                    warn($"{p}a(z) {keyword} fragmensnek csak egy régiója lehet (az UML szerint).", f);
                    break;
            }
            if (f.Kind == FragmentKind.Alt)
            {
                foreach (var operand in f.Operands.Where(o => string.IsNullOrWhiteSpace(o.Guard)))
                    warn($"{p}az alt fragmens egyik régiójának nincs feltétele (az utolsónál írd be: else).", f);
            }
        }
    }

    private static void ValidateStateMachine(UmlModel model, UmlStateMachine m,
        Action<string, object?> error, Action<string, object?> warn)
    {
        var p = $"[{m.Name}] ";

        if (string.IsNullOrWhiteSpace(m.Name))
            warn($"{p}az állapotgépnek nincs neve.", m);
        var className = StateMachineCodeGenerator.ClassName(m);
        if (model.Classes.Any(c => c.Name == className) ||
            model.StateMachines.Count(x => StateMachineCodeGenerator.ClassName(x) == className) > 1)
            warn($"{p}a generált „{className}” osztálynév ütközik egy másik osztállyal vagy állapotgéppel.", m);
        if (m.States.Count == 0)
        {
            warn($"{p}az állapotgép üres.", m);
            return;
        }

        string Name(UmlState s) => string.IsNullOrWhiteSpace(s.Name) ? "(névtelen)" : s.Name;

        // Hierarchia
        foreach (var s in m.States.Where(s => !string.IsNullOrEmpty(s.ParentId)))
        {
            var parent = m.FindState(s.ParentId);
            if (parent == null)
                warn($"{p}a(z) {Name(s)} szülője már nem létezik; a legfelső szinten jelenik meg.", s);
            else if (parent.Kind != StateKind.State)
                error($"{p}a(z) {Name(s)} szülője ({Name(parent)}) nem normál állapot – csak állapotnak lehetnek alállapotai.", s);
            else if (m.IsAncestor(s, parent) || parent.Id == s.Id)
                error($"{p}a(z) {Name(s)} körkörös hierarchiában szerepel.", s);
        }

        // Régiónként (legfelső szint + minden összetett állapot minden régiója) a kezdőállapot
        var topInitials = m.ChildrenOf(null).Where(s => s.Kind == StateKind.Initial).ToList();
        if (topInitials.Count == 0) warn($"{p}nincs kezdőállapot a legfelső szinten.", m);
        if (topInitials.Count > 1) error($"{p}a legfelső szinten több kezdőállapot van ({topInitials.Count} db).", topInitials[1]);

        foreach (var composite in m.States.Where(m.IsComposite))
        {
            bool enteredDirectly = m.Incoming(composite).Any();
            for (int r = 0; r < composite.RegionCount; r++)
            {
                var regionChildren = m.ChildrenOf(composite, r).Where(c => !UmlStateMachine.IsConnectionPoint(c)).ToList();
                var where = composite.RegionCount > 1 ? $"a(z) {Name(composite)} {r + 1}. régiójában" : $"a(z) {Name(composite)} állapotban";
                var initials = regionChildren.Where(c => c.Kind == StateKind.Initial).ToList();
                if (initials.Count > 1)
                    error($"{p}{where} több kezdőállapot van ({initials.Count} db).", initials[1]);
                if (initials.Count == 0 && enteredDirectly)
                    warn($"{p}{where} nincs kezdőállapot, pedig közvetlenül átmenet vezet az összetett állapotba.", composite);
                if (regionChildren.Count == 0 && composite.RegionCount > 1)
                    warn($"{p}{where} nincs egyetlen állapot sem (üres régió).", composite);
            }
            foreach (var kind in new[] { StateKind.ShallowHistory, StateKind.DeepHistory })
            {
                var histories = m.ChildrenOf(composite).Where(c => c.Kind == kind).ToList();
                if (histories.Count > 1)
                    error($"{p}a(z) {Name(composite)} állapotban több {UmlFormat.KindName(kind).ToLowerInvariant()} van.", histories[1]);
            }
        }

        // Átmenet két párhuzamos régió között (ugyanazon összetett állapoton belül) nem megengedett.
        foreach (var t in m.Transitions)
        {
            var source = m.FindState(t.SourceId);
            var target = m.FindState(t.TargetId);
            if (source == null || target == null) continue;
            var crossed = CrossedRegions(m, source, target);
            if (crossed != null)
                error($"{p}{Name(source)} → {Name(target)}: átmenet a(z) {Name(crossed)} két párhuzamos régiója között nem megengedett (használj fork/join-t).", t);
        }

        foreach (var s in m.States)
        {
            var incoming = m.Incoming(s).ToList();
            var outgoing = m.Outgoing(s).ToList();
            switch (s.Kind)
            {
                case StateKind.Initial:
                    if (incoming.Count > 0) error($"{p}a kezdőállapotba nem vezethet átmenet.", s);
                    if (outgoing.Count != 1)
                        error($"{p}a(z) {Name(s)} kezdőállapotból pontosan egy átmenetnek kell indulnia (most {outgoing.Count}).", s);
                    else
                    {
                        if (!string.IsNullOrWhiteSpace(outgoing[0].Trigger))
                            warn($"{p}a kezdőállapotból induló átmenetnek nem lehet eseménye.", outgoing[0]);
                        var target = m.FindState(outgoing[0].TargetId);
                        if (target != null && (target.ParentId ?? "") != (s.ParentId ?? "") &&
                            !(m.ParentOf(s) is { } region && m.IsAncestor(region, target)))
                            warn($"{p}a(z) {Name(s)} kezdőállapot a saját régióján kívülre mutat.", outgoing[0]);
                    }
                    break;

                case StateKind.Final:
                    if (outgoing.Count > 0) error($"{p}a(z) {Name(s)} végállapotból nem indulhat átmenet.", s);
                    break;

                case StateKind.ShallowHistory:
                case StateKind.DeepHistory:
                    if (m.ParentOf(s) is not { Kind: StateKind.State })
                        error($"{p}a(z) {Name(s)} előzmény csak összetett állapotban állhat.", s);
                    if (outgoing.Count > 1)
                        error($"{p}a(z) {Name(s)} előzményből legfeljebb egy (alapértelmezett) átmenet indulhat.", s);
                    if (incoming.Count == 0)
                        warn($"{p}a(z) {Name(s)} előzménybe nem vezet átmenet, így nincs hatása.", s);
                    break;

                case StateKind.Fork:
                    if (incoming.Count != 1) error($"{p}a(z) {Name(s)} forkba pontosan egy átmenet vezessen (most {incoming.Count}).", s);
                    if (outgoing.Count < 2) error($"{p}a(z) {Name(s)} forkból legalább két átmenet induljon.", s);
                    if (outgoing.Any(t => !string.IsNullOrWhiteSpace(t.Trigger) || !IsElseGuard(t.Guard)))
                        warn($"{p}a(z) {Name(s)} fork kimenő ágain nem lehet esemény vagy feltétel.", s);
                    if (outgoing.Select(t => m.FindState(t.TargetId)).Any(x => x != null && x.Kind is not (StateKind.State or StateKind.Final)))
                        warn($"{p}a(z) {Name(s)} fork ágai állapotokba vezessenek.", s);
                    if (!TargetsDistinctRegions(m, outgoing.Select(t => m.FindState(t.TargetId))))
                        warn($"{p}a(z) {Name(s)} fork ágai ugyanannak az összetett állapotnak különböző régióiba vezessenek.", s);
                    break;

                case StateKind.Join:
                    if (incoming.Count < 2) error($"{p}a(z) {Name(s)} joinba legalább két átmenet vezessen.", s);
                    if (outgoing.Count != 1) error($"{p}a(z) {Name(s)} joinból pontosan egy átmenet induljon (most {outgoing.Count}).", s);
                    if (!TargetsDistinctRegions(m, incoming.Select(t => m.FindState(t.SourceId))))
                        warn($"{p}a(z) {Name(s)} join bemenetei ugyanannak az összetett állapotnak különböző régióiból jöjjenek.", s);
                    break;

                case StateKind.EntryPoint:
                case StateKind.ExitPoint:
                {
                    var owner = m.ParentOf(s);
                    if (owner is not { Kind: StateKind.State })
                    {
                        error($"{p}a(z) {Name(s)} {UmlFormat.KindName(s.Kind).ToLowerInvariant()} csak összetett állapot szélén állhat.", s);
                        break;
                    }
                    if (s.Kind == StateKind.EntryPoint)
                    {
                        if (outgoing.Count == 0) warn($"{p}a(z) {Name(s)} belépési pontból nem indul átmenet.", s);
                        if (outgoing.Select(t => m.FindState(t.TargetId)).Any(x => x != null && !m.IsAncestor(owner, x)))
                            warn($"{p}a(z) {Name(s)} belépési pont a(z) {Name(owner)} belsejébe mutasson.", s);
                    }
                    else
                    {
                        if (outgoing.Count != 1) error($"{p}a(z) {Name(s)} kilépési pontból pontosan egy átmenet induljon.", s);
                        if (outgoing.Select(t => m.FindState(t.TargetId)).Any(x => x != null && (x.Id == owner.Id || m.IsAncestor(owner, x))))
                            warn($"{p}a(z) {Name(s)} kilépési pont a(z) {Name(owner)} állapoton kívülre mutasson.", s);
                        if (incoming.Select(t => m.FindState(t.SourceId)).Any(x => x != null && !m.IsAncestor(owner, x)))
                            warn($"{p}a(z) {Name(s)} kilépési pontba a(z) {Name(owner)} belsejéből vezessen átmenet.", s);
                    }
                    break;
                }

                case StateKind.Choice:
                    if (outgoing.Count < 2)
                        warn($"{p}a(z) {Name(s)} döntési pontnak legalább két kimenő ága legyen.", s);
                    if (outgoing.Count(t => IsElseGuard(t.Guard)) > 1)
                        warn($"{p}a(z) {Name(s)} döntési pontnak több feltétel nélküli („else”) ága van; csak az első számít.", s);
                    if (outgoing.Any(t => !string.IsNullOrWhiteSpace(t.Trigger)))
                        warn($"{p}a(z) {Name(s)} döntési pont ágain nem lehet esemény.", s);
                    break;

                default:
                    if (string.IsNullOrWhiteSpace(s.Name))
                        warn($"{p}névtelen állapot.", s);
                    if (outgoing.Count(t => string.IsNullOrWhiteSpace(t.Trigger) && IsElseGuard(t.Guard)) > 1)
                        warn($"{p}a(z) {Name(s)} állapotból több feltétel nélküli, esemény nélküli átmenet indul.", s);
                    break;
            }
        }

        // Állapotnevek (ezekből enum-tagok lesznek): azonos név → sorszámozott tag
        foreach (var group in m.States.Where(s => s.Kind is StateKind.State or StateKind.Final)
                                      .GroupBy(s => CSharpNames.ToPascalIdentifier(s.Name, "Allapot"))
                                      .Where(g => g.Count() > 1))
            warn($"{p}a(z) „{group.Key}” állapotnév többször szerepel (a kódban sorszámot kap).", group.First());

        foreach (var t in m.Transitions)
        {
            if (m.FindState(t.SourceId) == null || m.FindState(t.TargetId) == null)
                error($"{p}átmenet hiányzó végponttal.", t);
        }

        // Elérhetőség: a legfelső kezdőállapotból; összetett állapotba lépve a kezdőállapota is elérhető,
        // alállapotba lépve az ősei is aktívak (így azok kimenő átmenetei is).
        var topInitial = m.ChildrenOf(null).FirstOrDefault(s => s.Kind == StateKind.Initial);
        if (topInitial != null)
        {
            var reached = new HashSet<string>();
            var queue = new Queue<UmlState>();

            void Reach(UmlState s)
            {
                if (!reached.Add(s.Id)) return;
                queue.Enqueue(s);
                foreach (var a in m.Ancestors(s)) Reach(a);
                if (m.IsComposite(s))
                    foreach (var init in m.ChildrenOf(s).Where(c => c.Kind == StateKind.Initial)) Reach(init);
                if (s.Kind is StateKind.ShallowHistory or StateKind.DeepHistory && m.ParentOf(s) is { } owner) Reach(owner);
            }

            Reach(topInitial);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                foreach (var t in m.Outgoing(current))
                    if (m.FindState(t.TargetId) is { } next) Reach(next);
            }
            foreach (var s in m.States.Where(s => !reached.Contains(s.Id) && s.Kind is not (StateKind.Initial or StateKind.ShallowHistory or StateKind.DeepHistory)))
                warn($"{p}a(z) {Name(s)} állapot a kezdőállapotból nem érhető el.", s);
        }
    }

    /// <summary>
    /// Ha a két állapot ugyanannak az összetett állapotnak két különböző párhuzamos régiójában van,
    /// visszaadja ezt az összetett állapotot (különben null).
    /// </summary>
    private static UmlState? CrossedRegions(UmlStateMachine m, UmlState a, UmlState b)
    {
        // A közös ős alatti első elem régiója dönt.
        var chainA = new List<UmlState> { a };
        chainA.AddRange(m.Ancestors(a));
        var chainB = new List<UmlState> { b };
        chainB.AddRange(m.Ancestors(b));
        foreach (var x in chainA)
        {
            int idx = chainB.FindIndex(y => y.Id == x.Id);
            if (idx < 0) continue;
            // x a legközelebbi közös ős (vagy maga az egyik állapot)
            int ia = chainA.IndexOf(x);
            if (ia == 0 || idx == 0 || x.RegionCount <= 1) return null;
            var childA = chainA[ia - 1];
            var childB = chainB[idx - 1];
            if (UmlStateMachine.IsConnectionPoint(childA) || UmlStateMachine.IsConnectionPoint(childB)) return null;
            return m.RegionOf(childA) != m.RegionOf(childB) ? x : null;
        }
        return null;
    }

    /// <summary>Igaz, ha az állapotok ugyanazon összetett állapot különböző régióiban vannak.</summary>
    private static bool TargetsDistinctRegions(UmlStateMachine m, IEnumerable<UmlState?> states)
    {
        var list = states.Where(x => x != null).Select(x => x!).ToList();
        if (list.Count < 2) return true;
        for (int i = 0; i < list.Count; i++)
            for (int j = i + 1; j < list.Count; j++)
                if (CrossedRegions(m, list[i], list[j]) == null) return false;
        return true;
    }

    private static bool IsElseGuard(string? guard) =>
        string.IsNullOrWhiteSpace(guard) || guard.Trim().Equals("else", StringComparison.OrdinalIgnoreCase);

    private static bool IsInInheritanceCycle(UmlModel model, UmlClass start)
    {
        var visited = new HashSet<string>();
        var stack = new Stack<UmlClass>(model.Targets(start, RelationshipKind.Generalization));
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current.Id == start.Id) return true;
            if (!visited.Add(current.Id)) continue;
            foreach (var next in model.Targets(current, RelationshipKind.Generalization))
                stack.Push(next);
        }
        return false;
    }
}
