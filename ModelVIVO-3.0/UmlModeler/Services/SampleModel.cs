using UmlModeler.Core;

namespace UmlModeler.Services;

/// <summary>Indításkor megjelenő mintamodell (egyetemi nyilvántartás).</summary>
public static class SampleModel
{
    public static UmlModel Create()
    {
        var model = new UmlModel { Name = "Egyetem" };

        var szemely = new UmlClass
        {
            Name = "Szemely", Kind = ClassKind.AbstractClass, X = 60, Y = 60,
            Documentation = "Az egyetem minden polgárának közös őse."
        };
        szemely.Attributes.Add(new UmlAttribute { Name = "Nev", Type = "string", Visibility = UmlVisibility.Protected });
        szemely.Attributes.Add(new UmlAttribute { Name = "SzuletesiEv", Type = "int", Visibility = UmlVisibility.Protected });
        szemely.Operations.Add(new UmlOperation { Name = "Eletkor", ReturnType = "int", Parameters = "int aktualisEv" });

        var hallgato = new UmlClass { Name = "Hallgato", X = 60, Y = 300 };
        hallgato.Attributes.Add(new UmlAttribute { Name = "NeptunKod", Type = "string" });
        hallgato.Attributes.Add(new UmlAttribute { Name = "Evfolyam", Type = "int", DefaultValue = "1" });
        hallgato.Operations.Add(new UmlOperation { Name = "Beiratkozik", Parameters = "Kurzus kurzus" });

        var ertekelheto = new UmlClass { Name = "IErtekelheto", Kind = ClassKind.Interface, X = 380, Y = 60 };
        ertekelheto.Operations.Add(new UmlOperation { Name = "Atlag", ReturnType = "double" });

        var kurzus = new UmlClass { Name = "Kurzus", X = 420, Y = 320 };
        kurzus.Attributes.Add(new UmlAttribute { Name = "Cim", Type = "string" });
        kurzus.Attributes.Add(new UmlAttribute { Name = "Kredit", Type = "int" });
        kurzus.Attributes.Add(new UmlAttribute { Name = "Felev", Type = "Felev" });

        var felev = new UmlClass { Name = "Felev", Kind = ClassKind.Enumeration, X = 700, Y = 320 };
        felev.Attributes.Add(new UmlAttribute { Name = "Osz" });
        felev.Attributes.Add(new UmlAttribute { Name = "Tavasz" });

        var oktato = new UmlClass { Name = "Oktato", X = 380, Y = 560 };
        oktato.Attributes.Add(new UmlAttribute { Name = "Tanszek", Type = "string" });
        oktato.Operations.Add(new UmlOperation { Name = "Ertekel", Parameters = "Hallgato hallgato, int jegy" });

        foreach (var c in new[] { szemely, hallgato, ertekelheto, kurzus, felev, oktato })
            model.Classes.Add(c);

        model.Relationships.Add(new UmlRelationship
            { SourceId = hallgato.Id, TargetId = szemely.Id, Kind = RelationshipKind.Generalization });
        model.Relationships.Add(new UmlRelationship
            { SourceId = hallgato.Id, TargetId = ertekelheto.Id, Kind = RelationshipKind.Realization });
        model.Relationships.Add(new UmlRelationship
        {
            SourceId = kurzus.Id, TargetId = hallgato.Id, Kind = RelationshipKind.Aggregation,
            Name = "hallgatok", SourceMultiplicity = "0..*", TargetMultiplicity = "0..*"
        });
        // Két kapcsolat ugyanazon pár között: a Hallgato használja (függ) a Kurzust is → párhuzamos vonalak
        model.Relationships.Add(new UmlRelationship
            { SourceId = hallgato.Id, TargetId = kurzus.Id, Kind = RelationshipKind.Dependency });
        // Önmagába mutató asszociáció: egy személynek lehet mentora (aki szintén személy)
        model.Relationships.Add(new UmlRelationship
        {
            SourceId = szemely.Id, TargetId = szemely.Id, Kind = RelationshipKind.Association,
            Name = "mentor", SourceMultiplicity = "0..*", TargetMultiplicity = "0..1"
        });
        // Öröklés és kétirányú asszociáció: az oktató ismeri a kurzusait, a kurzus az oktatóit
        model.Relationships.Add(new UmlRelationship
            { SourceId = oktato.Id, TargetId = szemely.Id, Kind = RelationshipKind.Generalization });
        model.Relationships.Add(new UmlRelationship
        {
            SourceId = oktato.Id, TargetId = kurzus.Id, Kind = RelationshipKind.Association, IsBidirectional = true,
            Name = "kurzusok", SourceMultiplicity = "1..*", TargetMultiplicity = "0..*"
        });

        kurzus.Operations.Add(new UmlOperation { Name = "VanSzabadHely", ReturnType = "bool" });
        kurzus.Operations.Add(new UmlOperation { Name = "Felvesz", Parameters = "Hallgato hallgato" });

        model.StateMachines.Add(CreateStudentStateMachine(hallgato));
        model.StateMachines.Add(CreateCharacterStateMachine());
        model.StateMachines.Add(CreateExamStateMachine());
        model.SequenceDiagrams.Add(CreateEnrollmentSequence(hallgato, kurzus));
        model.Activities.Add(CreateEnrollmentActivity(kurzus));

        model.HookEvents();
        return model;
    }

    /// <summary>
    /// Játékkarakter életciklusa – összetett (egymásba ágyazott) állapotok, mély előzmény (H*),
    /// régiónkénti kezdő- és végállapot, döntési pontok és szinteken átívelő átmenetek.
    /// </summary>
    private static UmlStateMachine CreateCharacterStateMachine()
    {
        var m = new UmlStateMachine { Name = "Karakter", OrthogonalTransitions = true };

        UmlState Add(string name, StateKind kind, double x, double y, UmlState? parent = null)
        {
            var state = new UmlState { Name = name, Kind = kind, X = x, Y = y, ParentId = parent?.Id ?? "" };
            m.States.Add(state);
            return state;
        }

        void Go(UmlState from, UmlState to, string trigger = "", string guard = "", string effect = "") =>
            m.Transitions.Add(new UmlTransition
            {
                SourceId = from.Id, TargetId = to.Id, Trigger = trigger, Guard = guard, Effect = effect
            });

        // Karakter létrehozása
        var kezdo = Add("Kezdo", StateKind.Initial, 20, 30);
        var letrehozas = Add("Létrehozás", StateKind.State, 70, 20);
        var faj = Add("Fajválasztás", StateKind.State, 230, 20);
        var kaszt = Add("Kasztválasztás", StateKind.State, 420, 20);
        var attributum = Add("AttributumBeallitas", StateKind.State, 620, 20);
        var ellenorzes = Add("Ellenorzes", StateKind.State, 830, 100);

        // Aktív (összetett) állapot
        var aktiv = Add("Aktív", StateKind.State, 380, 210);
        aktiv.Width = 720;
        aktiv.Height = 560;
        var elozmeny = Add("Elozmeny", StateKind.DeepHistory, 400, 250, aktiv);
        var aktivKezdo = Add("AktivKezdo", StateKind.Initial, 460, 255, aktiv);
        var nyugalmi = Add("Nyugalmi", StateKind.State, 520, 245, aktiv);

        // Harcban (az Aktív-on belüli összetett állapot)
        var harcban = Add("Harcban", StateKind.State, 500, 360, aktiv);
        harcban.DoActivity = "Harci zene van";
        harcban.Width = 580;
        harcban.Height = 390;
        var tamad = Add("Támad", StateKind.State, 520, 440, harcban);
        var lepes = Add("Lepes", StateKind.Choice, 750, 444, harcban);
        var vedekezik = Add("Védekezik", StateKind.State, 930, 440, harcban);
        var harcraKesz = Add("Harcra kész", StateKind.State, 760, 540, harcban);
        var harcKezdo = Add("HarcKezdo", StateKind.Initial, 960, 550, harcban);
        var harcVege = Add("HarcVege", StateKind.Final, 1010, 610, harcban);
        var sebzes = Add("Sebzést kap", StateKind.State, 530, 660, harcban);
        var eletero = Add("Eletero", StateKind.Choice, 850, 664, harcban);

        // Aktív-on kívül
        var megallitva = Add("A játék meg van állítva", StateKind.State, 400, 840);
        var halal = Add("Halál", StateKind.State, 840, 840);
        var vege = Add("Vege", StateKind.Final, 878, 940);

        Go(kezdo, letrehozas);
        Go(letrehozas, faj);
        Go(faj, kaszt, trigger: "faj kiválasztva", effect: "faj beállítva");
        Go(kaszt, attributum, trigger: "kaszt választva", effect: "a kaszt beállítva");
        Go(attributum, ellenorzes, trigger: "attributum kiválasztva");
        Go(ellenorzes, attributum, trigger: "adatok hibasak");
        Go(ellenorzes, aktiv, trigger: "karakter aktiválás");

        Go(aktivKezdo, nyugalmi);
        Go(nyugalmi, harcban, trigger: "ellenfel megjelenik");
        Go(harcban, nyugalmi, trigger: "harc vege");

        Go(harcKezdo, harcraKesz);
        Go(harcraKesz, lepes, trigger: "Játékos köre van");
        Go(lepes, tamad, guard: "Támadást választja");
        Go(lepes, vedekezik, guard: "Védekezést választja");
        Go(tamad, harcraKesz, trigger: "végzett a támadással");
        Go(vedekezik, harcraKesz, trigger: "végzett a védekezéssel");
        Go(harcraKesz, sebzes, trigger: "Ellenfél köre van");
        Go(sebzes, eletero, trigger: "Ellenfél támadott", effect: "hp le lett vonva");
        Go(eletero, harcraKesz, guard: "hp > 0");
        Go(eletero, halal, guard: "hp <= 0");
        Go(harcraKesz, harcVege, guard: "nincs több ellenfél");

        Go(aktiv, megallitva, trigger: "Megállítja a játékot");
        Go(megallitva, elozmeny, trigger: "Folytatja a játékot");
        Go(halal, vege, trigger: "Koporsó lakó lett");
        return m;
    }

    /// <summary>Kurzusfelvétel folyamata – sávok, döntés, összevonás, párhuzamos ágak (fork/join).</summary>
    private static UmlActivity CreateEnrollmentActivity(UmlClass kurzus)
    {
        var a = new UmlActivity { Name = "KurzusFelvetel", ContextClassId = kurzus.Id };
        a.Partitions.Add(new UmlPartition { Name = "Hallgató", Width = 260 });
        a.Partitions.Add(new UmlPartition { Name = "Tanulmányi rendszer", Width = 480 });

        UmlActivityNode Node(string name, ActivityNodeKind kind, double x, double y)
        {
            var n = new UmlActivityNode { Name = name, Kind = kind, X = x, Y = y };
            a.Nodes.Add(n);
            return n;
        }

        var kezdo = Node("Kezdo", ActivityNodeKind.Initial, 140, 60);
        var kivalaszt = Node("Kurzus kiválasztása", ActivityNodeKind.Action, 80, 110);
        var jelentkezes = Node("Jelentkezés", ActivityNodeKind.Object, 170, 190);
        var ellenoriz = Node("Szabad hely ellenőrzése", ActivityNodeKind.Action, 360, 110);
        var dontes = Node("VanHely", ActivityNodeKind.Decision, 432, 200);
        var felvetel = Node("Hallgató felvétele", ActivityNodeKind.Action, 300, 280);
        var varolista = Node("Várólistára helyezés", ActivityNodeKind.Action, 500, 280);
        var fork = Node("Fork", ActivityNodeKind.Fork, 290, 360);
        var visszaigazol = Node("Visszaigazolás", ActivityNodeKind.SendSignal, 70, 400);
        var letszam = Node("Létszám frissítése", ActivityNodeKind.Action, 330, 400);
        var join = Node("Join", ActivityNodeKind.Join, 290, 480);
        var merge = Node("Merge", ActivityNodeKind.Merge, 432, 540);
        var vege = Node("Vege", ActivityNodeKind.Final, 436, 610);

        // Időesemény: a félév végén a várólista törlődik (külön, bemenet nélküli indulás)
        var felevVege = Node("Félév vége", ActivityNodeKind.TimeEvent, 660, 100);
        var torles = Node("Várólista törlése", ActivityNodeKind.Action, 600, 180);
        var torlesVege = Node("TorlesVege", ActivityNodeKind.FlowFinal, 690, 290);

        void Flow(UmlActivityNode from, UmlActivityNode to, string guard = "") =>
            a.Flows.Add(new UmlActivityFlow
            {
                SourceId = from.Id, TargetId = to.Id, Guard = guard,
                Kind = from.Kind == ActivityNodeKind.Object || to.Kind == ActivityNodeKind.Object
                    ? ActivityFlowKind.Object
                    : ActivityFlowKind.Control
            });

        Flow(kezdo, kivalaszt);
        Flow(kivalaszt, jelentkezes);   // objektumfolyam: a jelentkezés (objektum) létrejön
        Flow(jelentkezes, ellenoriz);   // objektumfolyam: a rendszer a jelentkezést dolgozza fel
        Flow(felevVege, torles);
        Flow(torles, torlesVege);
        Flow(ellenoriz, dontes);
        Flow(dontes, felvetel, "van szabad hely");
        Flow(dontes, varolista, "else");
        Flow(felvetel, fork);
        Flow(fork, visszaigazol);
        Flow(fork, letszam);
        Flow(visszaigazol, join);
        Flow(letszam, join);
        Flow(join, merge);
        Flow(varolista, merge);
        Flow(merge, vege);
        return a;
    }

    /// <summary>
    /// Vizsga – párhuzamos (ortogonális) régiók: az írásbeli és a szóbeli egyszerre zajlik.
    /// Fork indítja mindkettőt, join várja be őket; a kilépési pont megszakítja az egész vizsgát.
    /// </summary>
    private static UmlStateMachine CreateExamStateMachine()
    {
        var m = new UmlStateMachine { Name = "Vizsga", OrthogonalTransitions = true };

        UmlState Add(string name, StateKind kind, double x, double y, UmlState? parent = null, int region = 0)
        {
            var state = new UmlState { Name = name, Kind = kind, X = x, Y = y, ParentId = parent?.Id ?? "", RegionIndex = region };
            m.States.Add(state);
            return state;
        }

        void Go(UmlState from, UmlState to, string trigger = "", string guard = "") =>
            m.Transitions.Add(new UmlTransition { SourceId = from.Id, TargetId = to.Id, Trigger = trigger, Guard = guard });

        var kezdo = Add("Kezdo", StateKind.Initial, 20, 40);
        var jelentkezes = Add("Jelentkezés", StateKind.State, 70, 30);
        var fork = Add("Inditas", StateKind.Fork, 90, 120);

        var vizsgazik = Add("Vizsgázik", StateKind.State, 40, 170);
        vizsgazik.RegionCount = 2;
        vizsgazik.Width = 520;
        var irasbeli = Add("Írásbeli folyik", StateKind.State, 70, 230, vizsgazik, 0);
        var irasbeliKesz = Add("Írásbeli kész", StateKind.State, 320, 230, vizsgazik, 0);
        var szobeli = Add("Szóbeli folyik", StateKind.State, 70, 340, vizsgazik, 1);
        var szobeliKesz = Add("Szóbeli kész", StateKind.State, 320, 340, vizsgazik, 1);
        var megszakitas = Add("Megszakitas", StateKind.ExitPoint, 551, 240, vizsgazik);

        var join = Add("Bevaras", StateKind.Join, 640, 250);
        join.IsVertical = true;
        var eredmeny = Add("Eredmeny", StateKind.Choice, 700, 279);
        var sikeres = Add("Sikeres", StateKind.State, 790, 200);
        var sikertelen = Add("Sikertelen", StateKind.State, 790, 340);
        var kizarva = Add("Kizárva", StateKind.State, 640, 60);
        var vege = Add("Vege", StateKind.Final, 960, 280);

        Go(kezdo, jelentkezes);
        Go(jelentkezes, fork, trigger: "vizsga kezdődik");
        Go(fork, irasbeli);
        Go(fork, szobeli);
        Go(irasbeli, irasbeliKesz, trigger: "beadta");
        Go(szobeli, szobeliKesz, trigger: "felelt");
        Go(irasbeliKesz, join);
        Go(szobeliKesz, join);
        Go(join, eredmeny);
        Go(eredmeny, sikeres, guard: "pontszám >= 50");
        Go(eredmeny, sikertelen, guard: "else");
        Go(sikeres, vege);
        Go(sikertelen, vege);
        Go(irasbeli, megszakitas, trigger: "puskázás");
        Go(megszakitas, kizarva);
        Go(kizarva, vege);
        return m;
    }

    /// <summary>Beiratkozás egy kurzusra – életvonalak, hívások, válaszok és egy „alt” fragmens.</summary>
    private static UmlSequenceDiagram CreateEnrollmentSequence(UmlClass hallgato, UmlClass kurzus)
    {
        var d = new UmlSequenceDiagram { Name = "Beiratkozas" };

        var felhasznalo = new UmlLifeline { Name = "Felhasznalo", Kind = LifelineKind.Actor, X = 90 };
        var h = new UmlLifeline { Name = "h", ClassId = hallgato.Id, X = 300 };
        var k = new UmlLifeline { Name = "k", ClassId = kurzus.Id, X = 520 };
        foreach (var l in new[] { felhasznalo, h, k }) d.Lifelines.Add(l);

        UmlMessage Msg(UmlLifeline from, UmlLifeline to, MessageKind kind, string name, string args = "")
        {
            var m = new UmlMessage { SourceId = from.Id, TargetId = to.Id, Kind = kind, Name = name, Arguments = args };
            d.Messages.Add(m);
            return m;
        }

        Msg(felhasznalo, h, MessageKind.Synchronous, "Beiratkozik", "k");
        Msg(h, k, MessageKind.Synchronous, "VanSzabadHely");
        Msg(k, h, MessageKind.Reply, "szabad");
        var felvesz = Msg(h, k, MessageKind.Synchronous, "Felvesz", "h");
        Msg(k, h, MessageKind.Reply, "");
        var hiba = Msg(h, felhasznalo, MessageKind.Asynchronous, "Ertesites", "\"Betelt\"");
        Msg(h, felhasznalo, MessageKind.Reply, "");

        d.Fragments.Add(new UmlFragment
        {
            Kind = FragmentKind.Alt,
            Condition = "szabad",
            StartMessageId = felvesz.Id,
            EndMessageId = hiba.Id,
            Operands = { new UmlOperand { StartMessageId = hiba.Id, Guard = "else" } }
        });
        return d;
    }

    /// <summary>A hallgatói jogviszony életciklusa – minden állapotgép-elemet bemutat.</summary>
    private static UmlStateMachine CreateStudentStateMachine(UmlClass context)
    {
        var m = new UmlStateMachine { Name = "HallgatoiJogviszony", ContextClassId = context.Id };

        var kezdo = new UmlState { Name = "Kezdo", Kind = StateKind.Initial, X = 40, Y = 90 };
        var aktiv = new UmlState { Name = "Aktiv", X = 150, Y = 70, EntryAction = "JogviszonyKezdete" };
        var passziv = new UmlState { Name = "Passziv", X = 170, Y = 300 };
        var ellenorzes = new UmlState { Name = "Ellenorzes", Kind = StateKind.Choice, X = 470, Y = 80 };
        var vegzett = new UmlState { Name = "Vegzett", X = 640, Y = 70, EntryAction = "OklevelKiallitasa" };
        var vege = new UmlState { Name = "Vege", Kind = StateKind.Final, X = 690, Y = 260 };
        foreach (var s in new[] { kezdo, aktiv, passziv, ellenorzes, vegzett, vege })
            m.States.Add(s);

        void Add(UmlState from, UmlState to, string trigger = "", string guard = "", string effect = "") =>
            m.Transitions.Add(new UmlTransition
            {
                SourceId = from.Id, TargetId = to.Id, Trigger = trigger, Guard = guard, Effect = effect
            });

        Add(kezdo, aktiv);
        Add(aktiv, passziv, trigger: "Passzival");
        Add(passziv, aktiv, trigger: "Aktival");
        Add(aktiv, aktiv, trigger: "FelevLezaras", effect: "KreditekFrissitese");
        Add(aktiv, ellenorzes, trigger: "Zarovizsga");
        Add(ellenorzes, vegzett, guard: "EleglendoKredit");
        Add(ellenorzes, aktiv, effect: "HianyErtesites");
        Add(vegzett, vege);
        return m;
    }
}
