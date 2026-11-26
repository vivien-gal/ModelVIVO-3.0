using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using UmlModeler.Core;
using UmlModeler.Diagramming;
using UmlModeler.Services;

namespace UmlModeler;

/// <summary>
/// A főablak (Avalonia-változat, Windows / Linux / macOS): összeköti a modellt, a diagramfüleket,
/// a modellböngészőt, a tulajdonságpanelt és az ellenőrzési listát. A működése megegyezik a WPF-es
/// változatéval; ami eltér, az az Avalonia saját eszközei (fájlpárbeszéd, üzenetablak, táblázatok).
/// </summary>
public partial class MainWindow : Window
{
    private static readonly FilePickerFileType ModelFileType = new("UML Modeler modell (*.umlm)") { Patterns = new[] { "*.umlm" } };
    private static readonly FilePickerFileType JsonFileType = new("JSON fájl (*.json)") { Patterns = new[] { "*.json" } };
    private static readonly FilePickerFileType PngFileType = new("PNG kép (*.png)") { Patterns = new[] { "*.png" } };
    private static readonly FilePickerFileType XmiFileType = new("XMI fájl (*.xmi)") { Patterns = new[] { "*.xmi" } };

    private readonly UndoManager _undo = new();
    private readonly DispatcherTimer _settleTimer;
    private readonly HashSet<string> _expandedIds = new();

    private UmlModel _model = new();
    private string? _filePath;
    private bool _dirty;
    private bool _updatingTree;
    private bool _initialized;
    private bool _redrawPending;
    private bool _updatingKind;
    private bool _updatingCombos;
    private bool _closeConfirmed;
    private List<ValidationIssue> _lastIssues = new();

    /// <summary>Típusajánlatok az attribútumok típus-oszlopához (beépített típusok + a modell osztályai).</summary>
    public ObservableCollection<string> TypeSuggestions { get; } = new();

    /// <summary>Típusajánlatok a műveletek visszatérési típusához (a void-dal együtt).</summary>
    public ObservableCollection<string> ReturnTypeSuggestions { get; } = new();

    public MainWindow()
    {
        InitializeComponent();
        _initialized = true;

        // A gyakori változásokat (gépelés, húzás) összevonjuk: 350 ms nyugalom után
        // rögzítünk visszavonási pontot, frissítjük a fát, a füleket és az ellenőrzést.
        _settleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _settleTimer.Tick += SettleTimer_Tick;

        // Billentyűparancsok: a „tunnel” irány miatt a beviteli mezők előtt kapjuk meg őket.
        AddHandler(KeyDownEvent, Window_PreviewKeyDown, RoutingStrategies.Tunnel);

        // A táblázatsorok „✕” gombjai (a Click esemény a listáig buborékol).
        AttributesList.AddHandler(Button.ClickEvent, RowDelete_Click);
        OperationsList.AddHandler(Button.ClickEvent, RowDelete_Click);
        OperandsList.AddHandler(Button.ClickEvent, RowDelete_Click);

        DiagramView.SelectionChanged += (_, _) => UpdatePropertyPanel();
        DiagramView.ModeReset += (_, _) => SelectModeButton.IsChecked = true;
        DiagramView.StatusMessage += message => StatusText.Text = message;
        DiagramView.ClassDoubleClicked += (_, c) =>
        {
            DiagramView.Select(c);
            FocusLater(ClassNameBox);
        };

        SetModel(SampleModel.Create(), resetUndo: true);
        _dirty = false;
        UpdateTitle();
        StatusText.Text = "Mintamodell betöltve. Az állapotgép, a szekvencia- és az aktivitásdiagram a saját fülén található.";
    }

    // ================================================================ aktív szerkesztő

    private StateDiagramCanvas? ActiveStateCanvas => (EditorTabs.SelectedItem as TabItem)?.Tag as StateDiagramCanvas;
    private SequenceDiagramCanvas? ActiveSequenceCanvas => (EditorTabs.SelectedItem as TabItem)?.Tag as SequenceDiagramCanvas;
    private ActivityDiagramCanvas? ActiveActivityCanvas => (EditorTabs.SelectedItem as TabItem)?.Tag as ActivityDiagramCanvas;

    /// <summary>Az aktív fül szerkesztője (az osztálydiagram fülének nincs Tag-je).</summary>
    private IDiagramEditor ActiveEditor => (EditorTabs.SelectedItem as TabItem)?.Tag as IDiagramEditor ?? DiagramView;

    /// <summary>Az állapotgépek, szekvencia- és aktivitásdiagramok fülei.</summary>
    private List<TabItem> DocumentTabs =>
        EditorTabs.Items.OfType<TabItem>().Where(t => DocumentOf(t) != null).ToList();

    private IEnumerable<IDiagramEditor> DocumentEditors => DocumentTabs.Select(t => (IDiagramEditor)t.Tag!);

    private static object? DocumentOf(TabItem tab) => tab.Tag switch
    {
        StateDiagramCanvas s => s.Machine,
        SequenceDiagramCanvas q => q.Diagram,
        ActivityDiagramCanvas a => a.Activity,
        _ => null
    };

    private IEnumerable<object> Documents =>
        _model.StateMachines.Cast<object>().Concat(_model.SequenceDiagrams).Concat(_model.Activities);

    private bool ContainsDocument(object document) => document switch
    {
        UmlStateMachine m => _model.StateMachines.Contains(m),
        UmlSequenceDiagram d => _model.SequenceDiagrams.Contains(d),
        UmlActivity a => _model.Activities.Contains(a),
        _ => false
    };

    // ================================================================ modell kezelése

    private void SetModel(UmlModel model, bool resetUndo)
    {
        _settleTimer.Stop();

        _model.Changed -= Model_Changed;
        _model = model;
        _model.HookEvents();
        _model.Changed += Model_Changed;

        DiagramView.Model = model;
        ModelPanel.DataContext = model;
        ClassPanel.DataContext = null;
        StateMachinePanel.DataContext = null;
        LifelinePanel.DataContext = null;
        ActivityPanel.DataContext = null;
        UpdateTypeSuggestions(rebuild: true);

        RebuildDocumentTabs();

        if (resetUndo) _undo.Reset(ModelSerializer.ToJson(model));

        RefreshTree();
        RunValidation();
        UpdatePropertyPanel();
        UpdateUndoState();
    }

    private void Model_Changed(object? sender, EventArgs e)
    {
        // A sok egymást követő változást egyetlen újrarajzolásba vonjuk össze.
        if (!_redrawPending)
        {
            _redrawPending = true;
            Dispatcher.UIThread.Post(() =>
            {
                _redrawPending = false;
                DiagramView.Redraw();
                foreach (var editor in DocumentEditors) editor.Redraw();
            }, DispatcherPriority.Render);
        }

        if (!_dirty)
        {
            _dirty = true;
            UpdateTitle();
        }
        _settleTimer.Stop();
        _settleTimer.Start();
    }

    private void SettleTimer_Tick(object? sender, EventArgs e)
    {
        _settleTimer.Stop();
        _undo.Record(ModelSerializer.ToJson(_model));
        UpdateTypeSuggestions(rebuild: false);
        SyncDocumentTabs();
        RefreshTree();
        RunValidation();
        UpdateInfoTexts();
        UpdateUndoState();
    }

    private void UpdateTitle()
    {
        var name = _filePath != null ? Path.GetFileName(_filePath) : "névtelen";
        Title = $"UML Modeler – {name}{(_dirty ? " *" : "")}";
    }

    // ================================================================ diagramfülek

    private void RebuildDocumentTabs()
    {
        foreach (var tab in DocumentTabs) EditorTabs.Items.Remove(tab);
        foreach (var document in Documents) EditorTabs.Items.Add(CreateDocumentTab(document));
        EditorTabs.SelectedItem = ClassDiagramTab;
    }

    private void SyncDocumentTabs()
    {
        var tabs = DocumentTabs;
        foreach (var tab in tabs)
        {
            var document = DocumentOf(tab)!;
            if (!ContainsDocument(document))
                EditorTabs.Items.Remove(tab);
            else
            {
                var header = TabHeader(document);
                if (!Equals(tab.Header, header)) tab.Header = header;
            }
        }
        foreach (var document in Documents.Where(d => tabs.All(t => !ReferenceEquals(DocumentOf(t), d))))
            EditorTabs.Items.Add(CreateDocumentTab(document));
        if (EditorTabs.SelectedItem == null) EditorTabs.SelectedItem = ClassDiagramTab;
    }

    private static string TabHeader(object document) => document switch
    {
        UmlStateMachine m => $"Állapotgép: {m.Name}",
        UmlSequenceDiagram d => $"Szekvencia: {d.Name}",
        UmlActivity a => $"Aktivitás: {a.Name}",
        _ => "?"
    };

    private TabItem CreateDocumentTab(object document) => document switch
    {
        UmlStateMachine m => CreateStateMachineTab(m),
        UmlSequenceDiagram d => CreateSequenceTab(d),
        UmlActivity a => CreateActivityTab(a),
        _ => throw new ArgumentException("Ismeretlen diagramtípus.", nameof(document))
    };

    /// <summary>Fül összeállítása: eszköztár + görgethető vászon.</summary>
    private static TabItem BuildTab(object document, Panel toolBar, Control canvas)
    {
        var bar = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD)),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(4, 2),
            Child = toolBar
        };

        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);
        dock.Children.Add(new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)),
            BorderThickness = new Thickness(1),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = canvas
            }
        });
        return new TabItem { Header = TabHeader(document), Content = dock, Tag = canvas };
    }

    private static WrapPanel NewToolBar() => new() { Orientation = Orientation.Horizontal };

    private static void AddSeparator(Panel toolBar) =>
        toolBar.Children.Add(new Avalonia.Controls.Shapes.Rectangle
        {
            Width = 1,
            Fill = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)),
            Margin = new Thickness(4, 3)
        });

    /// <summary>Módválasztó gomb a fül eszköztárára.</summary>
    private static RadioButton AddModeButton(Panel toolBar, string group, Control canvas,
        string text, string tip, Action activate, bool isChecked = false)
    {
        var rb = new RadioButton { Content = text, GroupName = group, IsChecked = isChecked, Margin = new Thickness(2, 0, 6, 0) };
        ToolTip.SetTip(rb, tip);
        rb.IsCheckedChanged += (_, _) =>
        {
            if (rb.IsChecked != true) return;
            activate();
            canvas.Focus();
        };
        toolBar.Children.Add(rb);
        return rb;
    }

    private TabItem CreateStateMachineTab(UmlStateMachine machine)
    {
        var canvas = new StateDiagramCanvas(machine)
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };

        var toolBar = NewToolBar();
        var group = "StateMode_" + machine.Id;
        var selectButton = AddModeButton(toolBar, group, canvas, "Kijelölés", "Kijelölés és mozgatás (Esc)", canvas.SetSelectMode, isChecked: true);
        AddSeparator(toolBar);
        AddModeButton(toolBar, group, canvas, "● Kezdőállapot", "Új kezdőállapot (régiónként egy)", () => canvas.StartAddState(StateKind.Initial));
        AddModeButton(toolBar, group, canvas, "▢ Állapot", "Új állapot", () => canvas.StartAddState(StateKind.State));
        AddModeButton(toolBar, group, canvas, "◇ Döntés", "Új döntési pont (choice)", () => canvas.StartAddState(StateKind.Choice));
        AddModeButton(toolBar, group, canvas, "◉ Végállapot", "Új végállapot", () => canvas.StartAddState(StateKind.Final));
        AddModeButton(toolBar, group, canvas, "Ⓗ Előzmény", "Sekély előzmény (H): az összetett állapot utoljára aktív közvetlen alállapotába tér vissza", () => canvas.StartAddState(StateKind.ShallowHistory));
        AddModeButton(toolBar, group, canvas, "Ⓗ* Mély előzmény", "Mély előzmény (H*): az utoljára aktív legbelső állapotba tér vissza", () => canvas.StartAddState(StateKind.DeepHistory));
        AddSeparator(toolBar);
        AddModeButton(toolBar, group, canvas, "▬ Fork", "Elágaztatás: egyszerre több párhuzamos régióba lép be", () => canvas.StartAddState(StateKind.Fork));
        AddModeButton(toolBar, group, canvas, "▬ Join", "Szinkronizáció: megvárja, hogy minden bemenő ág forrása aktív legyen", () => canvas.StartAddState(StateKind.Join));
        AddModeButton(toolBar, group, canvas, "○ Belépési pont", "Belépési pont egy összetett állapot szélén", () => canvas.StartAddState(StateKind.EntryPoint));
        AddModeButton(toolBar, group, canvas, "⊗ Kilépési pont", "Kilépési pont egy összetett állapot szélén", () => canvas.StartAddState(StateKind.ExitPoint));
        AddSeparator(toolBar);
        AddModeButton(toolBar, group, canvas, "→ Átmenet", "Új átmenet: forrás → cél", canvas.StartAddTransition);

        canvas.ModeReset += (_, _) => selectButton.IsChecked = true;
        canvas.SelectionChanged += (_, _) => UpdatePropertyPanel();
        canvas.StatusMessage += message => StatusText.Text = message;
        canvas.StateDoubleClicked += (_, s) =>
        {
            canvas.Select(s);
            FocusLater(StateNameBox);
        };

        return BuildTab(machine, toolBar, canvas);
    }

    private TabItem CreateSequenceTab(UmlSequenceDiagram diagram)
    {
        var canvas = new SequenceDiagramCanvas(diagram, _model)
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };

        var toolBar = NewToolBar();
        var group = "SequenceMode_" + diagram.Id;
        var selectButton = AddModeButton(toolBar, group, canvas, "Kijelölés", "Kijelölés, életvonal vízszintes és üzenet függőleges húzása (Esc)", canvas.SetSelectMode, isChecked: true);
        AddSeparator(toolBar);
        AddModeButton(toolBar, group, canvas, "▭ Objektum", "Új életvonal (objektum)", () => canvas.StartAddLifeline(LifelineKind.Object));
        AddModeButton(toolBar, group, canvas, "☺ Aktor", "Új életvonal (aktor)", () => canvas.StartAddLifeline(LifelineKind.Actor));
        AddSeparator(toolBar);
        AddModeButton(toolBar, group, canvas, "→ Hívás", "Szinkron hívás (teli nyílhegy)", () => canvas.StartAddMessage(MessageKind.Synchronous));
        AddModeButton(toolBar, group, canvas, "⇢ Aszinkron", "Aszinkron üzenet (nyitott nyílhegy)", () => canvas.StartAddMessage(MessageKind.Asynchronous));
        AddModeButton(toolBar, group, canvas, "⇠ Válasz", "Válaszüzenet (szaggatott)", () => canvas.StartAddMessage(MessageKind.Reply));
        AddModeButton(toolBar, group, canvas, "«create»", "Létrehozó üzenet", () => canvas.StartAddMessage(MessageKind.Create));
        AddModeButton(toolBar, group, canvas, "«destroy»", "Megszüntető üzenet", () => canvas.StartAddMessage(MessageKind.Destroy));
        AddSeparator(toolBar);
        AddModeButton(toolBar, group, canvas, "alt", "Elágazás (régiónként egy ág)", () => canvas.StartAddFragment(FragmentKind.Alt));
        AddModeButton(toolBar, group, canvas, "opt", "Opcionális szakasz", () => canvas.StartAddFragment(FragmentKind.Opt));
        AddModeButton(toolBar, group, canvas, "loop", "Ciklus", () => canvas.StartAddFragment(FragmentKind.Loop));
        AddModeButton(toolBar, group, canvas, "par", "Párhuzamos végrehajtás", () => canvas.StartAddFragment(FragmentKind.Par));

        canvas.ModeReset += (_, _) => selectButton.IsChecked = true;
        canvas.SelectionChanged += (_, _) => UpdatePropertyPanel();
        canvas.StatusMessage += message => StatusText.Text = message;
        canvas.LifelineDoubleClicked += (_, l) =>
        {
            canvas.Select(l);
            FocusLater(LifelineNameBox);
        };

        return BuildTab(diagram, toolBar, canvas);
    }

    private TabItem CreateActivityTab(UmlActivity activity)
    {
        var canvas = new ActivityDiagramCanvas(activity)
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };

        var toolBar = NewToolBar();
        var group = "ActivityMode_" + activity.Id;
        var selectButton = AddModeButton(toolBar, group, canvas, "Kijelölés", "Kijelölés és mozgatás (Esc)", canvas.SetSelectMode, isChecked: true);
        AddSeparator(toolBar);
        AddModeButton(toolBar, group, canvas, "● Kezdő", "Kezdőcsomópont", () => canvas.StartAddNode(ActivityNodeKind.Initial));
        AddModeButton(toolBar, group, canvas, "▢ Akció", "Akció (tevékenység)", () => canvas.StartAddNode(ActivityNodeKind.Action));
        AddModeButton(toolBar, group, canvas, "▭ Objektum", "Objektumcsomópont", () => canvas.StartAddNode(ActivityNodeKind.Object));
        AddModeButton(toolBar, group, canvas, "◇ Döntés", "Döntés (feltételes elágazás)", () => canvas.StartAddNode(ActivityNodeKind.Decision));
        AddModeButton(toolBar, group, canvas, "◇ Merge", "Összevonás (az ágak újraegyesítése)", () => canvas.StartAddNode(ActivityNodeKind.Merge));
        AddModeButton(toolBar, group, canvas, "▬ Fork", "Elágaztatás (párhuzamos ágak indítása)", () => canvas.StartAddNode(ActivityNodeKind.Fork));
        AddModeButton(toolBar, group, canvas, "▬ Join", "Szinkronizáció (párhuzamos ágak bevárása)", () => canvas.StartAddNode(ActivityNodeKind.Join));
        AddModeButton(toolBar, group, canvas, "◉ Vége", "Tevékenység vége", () => canvas.StartAddNode(ActivityNodeKind.Final));
        AddModeButton(toolBar, group, canvas, "⊗ Folyam vége", "Folyam vége (csak az adott ág ér véget)", () => canvas.StartAddNode(ActivityNodeKind.FlowFinal));
        AddSeparator(toolBar);
        AddModeButton(toolBar, group, canvas, "▷ Jelküldés", "Jel (esemény) küldése – jobbra mutató ötszög", () => canvas.StartAddNode(ActivityNodeKind.SendSignal));
        AddModeButton(toolBar, group, canvas, "◁ Jelfogadás", "Jel (esemény) fogadása – bevágott téglalap; bemenet nélkül el is indíthatja a folyamatot", () => canvas.StartAddNode(ActivityNodeKind.AcceptEvent));
        AddModeButton(toolBar, group, canvas, "⧗ Időesemény", "Időesemény (pl. „minden hónap 1-jén”, „30 perc után”)", () => canvas.StartAddNode(ActivityNodeKind.TimeEvent));
        AddSeparator(toolBar);
        AddModeButton(toolBar, group, canvas, "→ Folyam", "Vezérlési folyam: forrás → cél", () => canvas.StartAddFlow());
        AddModeButton(toolBar, group, canvas, "⇢ Objektumfolyam", "Objektumfolyam (szaggatott): objektumcsomóponthoz vagy -ból", () => canvas.StartAddFlow(objectFlow: true));
        AddSeparator(toolBar);
        var laneButton = new Button { Content = "+ Sáv", Padding = new Thickness(6, 2) };
        ToolTip.SetTip(laneButton, "Új partíció (úszósáv) a jobb szélen");
        laneButton.Click += (_, _) => canvas.AddPartition();
        toolBar.Children.Add(laneButton);

        canvas.ModeReset += (_, _) => selectButton.IsChecked = true;
        canvas.SelectionChanged += (_, _) => UpdatePropertyPanel();
        canvas.StatusMessage += message => StatusText.Text = message;
        canvas.NodeDoubleClicked += (_, n) =>
        {
            canvas.Select(n);
            FocusLater(ActivityNodeNameBox);
        };

        return BuildTab(activity, toolBar, canvas);
    }

    private IDiagramEditor? ActivateDocumentTab(object document)
    {
        var tab = DocumentTabs.FirstOrDefault(t => ReferenceEquals(DocumentOf(t), document));
        if (tab == null)
        {
            SyncDocumentTabs();
            tab = DocumentTabs.FirstOrDefault(t => ReferenceEquals(DocumentOf(t), document));
        }
        if (tab == null) return null;
        EditorTabs.SelectedItem = tab;
        return (IDiagramEditor)tab.Tag!;
    }

    private void EditorTabs_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // A belső vezérlők (pl. legördülő listák) SelectionChanged eseménye is ide buborékolhat.
        if (!_initialized || !ReferenceEquals(e.Source, EditorTabs)) return;
        UpdatePropertyPanel();
    }

    private void NewStateMachine_Click(object? sender, RoutedEventArgs e) => NewStateMachine();

    private void NewStateMachine()
    {
        FlushPendingChanges();

        var context = ActiveStateCanvas == null ? DiagramView.Selected as UmlClass : null;
        if (context?.Kind is ClassKind.Interface or ClassKind.Enumeration) context = null;
        var baseName = context != null && CSharpNames.IsValidIdentifier(context.Name)
            ? context.Name + "Allapotgep"
            : "Allapotgep";

        var machine = new UmlStateMachine
        {
            Name = _model.CreateUniqueStateMachineName(baseName),
            ContextClassId = context?.Id ?? ""
        };
        machine.States.Add(new UmlState { Name = "Kezdo", Kind = StateKind.Initial, X = 40, Y = 60 });
        _model.StateMachines.Add(machine);

        SyncDocumentTabs();
        ActivateDocumentTab(machine);
        StatusText.Text = $"„{machine.Name}” állapotgép létrehozva" +
                          (context != null ? $" a(z) {context.Name} osztályhoz." : ".") +
                          " Adj hozzá állapotokat a fül eszköztárával.";
    }

    private void NewSequence_Click(object? sender, RoutedEventArgs e) => NewSequence();

    private void NewSequence()
    {
        FlushPendingChanges();

        var cls = ReferenceEquals(ActiveEditor, DiagramView) ? DiagramView.Selected as UmlClass : null;
        var diagram = new UmlSequenceDiagram
        {
            Name = _model.CreateUniqueSequenceName(cls != null ? cls.Name + "Szekvencia" : "Szekvencia")
        };
        diagram.Lifelines.Add(new UmlLifeline { Name = "Felhasznalo", Kind = LifelineKind.Actor, X = 90 });
        if (cls != null)
            diagram.Lifelines.Add(new UmlLifeline { Name = CSharpNames.ToCamelCase(cls.Name), ClassId = cls.Id, X = 300 });
        _model.SequenceDiagrams.Add(diagram);

        SyncDocumentTabs();
        ActivateDocumentTab(diagram);
        StatusText.Text = $"„{diagram.Name}” szekvenciadiagram létrehozva. Adj hozzá életvonalakat és üzeneteket a fül eszköztárával.";
    }

    private void NewActivity_Click(object? sender, RoutedEventArgs e) => NewActivity();

    private void NewActivity()
    {
        FlushPendingChanges();

        var context = ReferenceEquals(ActiveEditor, DiagramView) ? DiagramView.Selected as UmlClass : null;
        var activity = new UmlActivity
        {
            Name = _model.CreateUniqueActivityName(context != null ? context.Name + "Aktivitas" : "Aktivitas"),
            ContextClassId = context?.Id ?? ""
        };
        activity.Nodes.Add(new UmlActivityNode { Name = "Kezdo", Kind = ActivityNodeKind.Initial, X = 60, Y = 60 });
        _model.Activities.Add(activity);

        SyncDocumentTabs();
        ActivateDocumentTab(activity);
        StatusText.Text = $"„{activity.Name}” aktivitásdiagram létrehozva. Adj hozzá akciókat és folyamokat a fül eszköztárával.";
    }

    private async void DeleteDiagram_Click(object? sender, RoutedEventArgs e)
    {
        var document = EditorTabs.SelectedItem is TabItem tab ? DocumentOf(tab) : null;
        if (document == null)
        {
            await Dialogs.ShowMessage(this, "Diagram törlése",
                "Előbb nyisd meg a törlendő diagram fülét (állapotgép, szekvencia vagy aktivitás).");
            return;
        }
        var name = document switch { UmlStateMachine m => m.Name, UmlSequenceDiagram d => d.Name, UmlActivity a => a.Name, _ => "?" };
        if (!await Dialogs.Confirm(this, "Diagram törlése", $"Biztosan törlöd a(z) „{name}” diagramot?\n(Visszavonható: Ctrl+Z)"))
            return;

        if (document is UmlStateMachine machine) _model.StateMachines.Remove(machine);
        if (document is UmlSequenceDiagram sequence) _model.SequenceDiagrams.Remove(sequence);
        if (document is UmlActivity activity) _model.Activities.Remove(activity);
        SyncDocumentTabs();
        EditorTabs.SelectedItem = ClassDiagramTab;
        StatusText.Text = $"„{name}” törölve.";
    }

    private void ClearContextClass_Click(object? sender, RoutedEventArgs e)
    {
        if (StateMachinePanel.DataContext is UmlStateMachine m) m.ContextClassId = "";
        SetComboSelection(ContextClassCombo, null);
    }

    private void AddRegion_Click(object? sender, RoutedEventArgs e)
    {
        if (ActiveEditor.Selected is not UmlState s || s.Kind != StateKind.State) return;
        s.RegionCount++;
        StatusText.Text = $"„{s.Name}” mostantól {s.RegionCount} párhuzamos régióból áll. Az új régió a doboz alján van.";
        UpdateInfoTexts();
    }

    private void RemoveRegion_Click(object? sender, RoutedEventArgs e)
    {
        if (ActiveEditor.Selected is not UmlState s || ActiveStateCanvas is not { } canvas || s.RegionCount <= 1) return;
        int last = s.RegionCount - 1;
        foreach (var child in canvas.Machine.ChildrenOf(s, last).ToList())
            child.RegionIndex = last - 1;
        s.RegionCount--;
        StatusText.Text = $"„{s.Name}” utolsó régiója megszűnt; az elemei az előző régióba kerültek.";
        UpdateInfoTexts();
    }

    private void DetachState_Click(object? sender, RoutedEventArgs e)
    {
        if (ActiveEditor.Selected is not UmlState s || ActiveStateCanvas is not { } canvas) return;
        var parent = canvas.Machine.ParentOf(s);
        if (parent == null) return;
        s.ParentId = parent.ParentId ?? "";
        s.RegionIndex = parent.RegionIndex;
        var offset = Math.Max(40, parent.Width > 0 ? parent.Width : 200);
        foreach (var x in canvas.Machine.Descendants(s).Append(s)) x.X += offset;
        StatusText.Text = $"„{s.Name}” kiemelve a(z) „{parent.Name}” állapotból.";
        UpdateInfoTexts();
    }

    private void ClearLifelineClass_Click(object? sender, RoutedEventArgs e)
    {
        if (LifelinePanel.DataContext is UmlLifeline l) l.ClassId = "";
        SetComboSelection(LifelineClassCombo, null);
    }

    private async void AddOperand_Click(object? sender, RoutedEventArgs e)
    {
        if (FragmentPanel.DataContext is not UmlFragment f || ActiveSequenceCanvas is not { } canvas) return;
        var d = canvas.Diagram;
        var range = d.RangeOf(f);
        if (range == null) return;
        int lastStart = d.RegionsOf(f).Max(r => r.Start);
        if (lastStart + 1 > range.Value.End)
        {
            await Dialogs.ShowMessage(this, "Új régió",
                "Nincs több üzenet a keretben, amellyel új régió kezdődhetne. Minden régió egy üzenettel kezdődik: " +
                "vegyél fel újabb üzenetet a keretbe, vagy rajzold újra a fragmenst nagyobb tartományra.");
            return;
        }
        f.Operands.Add(new UmlOperand
        {
            StartMessageId = d.Messages[lastStart + 1].Id,
            Guard = f.Kind == FragmentKind.Alt ? "else" : ""
        });
        UpdatePropertyPanel();
        StatusText.Text = $"Új régió a(z) {UmlFormat.Keyword(f.Kind)} fragmensben (a {lastStart + 2}. üzenettől).";
    }

    private void RemoveOperand_Click(object? sender, RoutedEventArgs e)
    {
        if (FragmentPanel.DataContext is not UmlFragment f || f.Operands.Count == 0) return;
        f.Operands.RemoveAt(f.Operands.Count - 1);
        UpdatePropertyPanel();
    }

    private void ClearActivityContext_Click(object? sender, RoutedEventArgs e)
    {
        if (ActivityPanel.DataContext is UmlActivity a) a.ContextClassId = "";
        SetComboSelection(ActivityContextCombo, null);
    }

    private void MovePartitionLeft_Click(object? sender, RoutedEventArgs e) => ActiveActivityCanvas?.MoveSelectedPartition(-1);
    private void MovePartitionRight_Click(object? sender, RoutedEventArgs e) => ActiveActivityCanvas?.MoveSelectedPartition(+1);

    private void PartitionWidthBox_LostFocus(object? sender, RoutedEventArgs e) => ApplyPartitionWidth();

    private void PartitionWidthBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ApplyPartitionWidth();
        e.Handled = true;
    }

    private void ApplyPartitionWidth()
    {
        if (PartitionPanel.DataContext is not UmlPartition p) return;
        if (double.TryParse(PartitionWidthBox.Text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var w) ||
            double.TryParse(PartitionWidthBox.Text, out w))
            p.Width = w;
        PartitionWidthBox.Text = p.Width.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
    }

    private void ReverseFlow_Click(object? sender, RoutedEventArgs e)
    {
        if (ActiveEditor.Selected is not UmlActivityFlow f) return;
        (f.SourceId, f.TargetId) = (f.TargetId, f.SourceId);
        UpdateInfoTexts();
    }

    private void MoveMessageUp_Click(object? sender, RoutedEventArgs e) => ActiveSequenceCanvas?.MoveSelectedMessage(-1);
    private void MoveMessageDown_Click(object? sender, RoutedEventArgs e) => ActiveSequenceCanvas?.MoveSelectedMessage(+1);

    private void ReverseMessage_Click(object? sender, RoutedEventArgs e)
    {
        if (ActiveEditor.Selected is not UmlMessage m) return;
        (m.SourceId, m.TargetId) = (m.TargetId, m.SourceId);
        UpdateInfoTexts();
    }

    // ================================================================ táblázatsorok

    private void AddAttribute_Click(object? sender, RoutedEventArgs e)
    {
        if (ClassPanel.DataContext is not UmlClass c) return;
        int i = c.Attributes.Count + 1;
        string baseName = c.Kind == ClassKind.Enumeration ? "Ertek" : "attributum";
        while (c.Attributes.Any(a => a.Name == baseName + i)) i++;
        c.Attributes.Add(new UmlAttribute
        {
            Name = baseName + i,
            Type = c.Kind == ClassKind.Enumeration ? "" : "int",
            Visibility = c.Kind == ClassKind.Enumeration ? UmlVisibility.Public : UmlVisibility.Private
        });
        UpdateInfoTexts();
    }

    private void AddOperation_Click(object? sender, RoutedEventArgs e)
    {
        if (ClassPanel.DataContext is not UmlClass c) return;
        int i = c.Operations.Count + 1;
        while (c.Operations.Any(o => o.Name == "Muvelet" + i)) i++;
        c.Operations.Add(new UmlOperation
        {
            Name = "Muvelet" + i,
            ReturnType = "void",
            Visibility = UmlVisibility.Public,
            IsAbstract = c.Kind == ClassKind.Interface
        });
    }

    /// <summary>A táblázatsorok „✕” gombja: az adott sor (attribútum, művelet vagy régió) törlése.</summary>
    private void RowDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not Button { DataContext: { } item } button || !button.Classes.Contains("RowDelete")) return;
        switch (item)
        {
            case UmlAttribute a when ClassPanel.DataContext is UmlClass c:
                c.Attributes.Remove(a);
                UpdateInfoTexts();
                break;
            case UmlOperation o when ClassPanel.DataContext is UmlClass c:
                c.Operations.Remove(o);
                break;
            case OperandRow row when FragmentPanel.DataContext is UmlFragment f:
                f.Operands.Remove(row.Operand);
                UpdatePropertyPanel();
                break;
        }
        e.Handled = true;
    }

    // ================================================================ visszavonás

    private void DoUndo()
    {
        FlushPendingChanges();
        if (!_undo.CanUndo) return;
        RestoreState(_undo.Undo());
        StatusText.Text = "Visszavonva.";
    }

    private void DoRedo()
    {
        FlushPendingChanges();
        if (!_undo.CanRedo) return;
        RestoreState(_undo.Redo());
        StatusText.Text = "Újra végrehajtva.";
    }

    private void FlushPendingChanges()
    {
        if (_settleTimer.IsEnabled) SettleTimer_Tick(this, EventArgs.Empty);
    }

    private void RestoreState(string json)
    {
        var activeDocumentId = EditorTabs.SelectedItem is TabItem tab ? IdOf(DocumentOf(tab)) : null;
        var selectedId = IdOf(ActiveEditor.Selected);

        SetModel(ModelSerializer.FromJson(json), resetUndo: false);

        object? document = (object?)_model.FindStateMachine(activeDocumentId)
                           ?? (object?)_model.FindSequenceDiagram(activeDocumentId)
                           ?? _model.FindActivity(activeDocumentId);
        if (document != null)
        {
            var editor = ActivateDocumentTab(document);
            if (editor != null && selectedId != null) editor.Select(FindInDocument(document, selectedId));
        }
        else if (selectedId != null)
        {
            DiagramView.Select((object?)_model.FindClass(selectedId) ?? _model.FindRelationship(selectedId));
        }
        _dirty = true;
        UpdateTitle();
    }

    private static object? FindInDocument(object document, string id) => document switch
    {
        UmlStateMachine m => (object?)m.FindState(id) ?? m.Transitions.FirstOrDefault(t => t.Id == id),
        UmlSequenceDiagram d => (object?)d.FindLifeline(id) ?? (object?)d.FindMessage(id) ?? d.Fragments.FirstOrDefault(f => f.Id == id),
        UmlActivity a => (object?)a.FindNode(id) ?? (object?)a.Flows.FirstOrDefault(f => f.Id == id) ?? a.Partitions.FirstOrDefault(p => p.Id == id),
        _ => null
    };

    private static string? IdOf(object? element) => element switch
    {
        UmlClass c => c.Id,
        UmlRelationship r => r.Id,
        UmlStateMachine m => m.Id,
        UmlState s => s.Id,
        UmlTransition t => t.Id,
        UmlSequenceDiagram d => d.Id,
        UmlLifeline l => l.Id,
        UmlMessage msg => msg.Id,
        UmlFragment f => f.Id,
        UmlActivity a => a.Id,
        UmlActivityNode n => n.Id,
        UmlActivityFlow af => af.Id,
        UmlPartition p => p.Id,
        _ => null
    };

    private void UpdateUndoState()
    {
        UndoMenuItem.IsEnabled = UndoButton.IsEnabled = _undo.CanUndo;
        RedoMenuItem.IsEnabled = RedoButton.IsEnabled = _undo.CanRedo;
    }

    // ================================================================ tulajdonságpanel

    private void UpdatePropertyPanel()
    {
        var stateCanvas = ActiveStateCanvas;
        var sequenceCanvas = ActiveSequenceCanvas;
        var activityCanvas = ActiveActivityCanvas;
        var selected = ActiveEditor.Selected;
        bool classTab = stateCanvas == null && sequenceCanvas == null && activityCanvas == null;
        DeleteButton.IsEnabled = selected != null;

        ModelPanel.IsVisible = classTab && selected == null;
        ClassPanel.IsVisible = classTab && selected is UmlClass;
        RelationshipPanel.IsVisible = classTab && selected is UmlRelationship;
        StateMachinePanel.IsVisible = stateCanvas != null && selected == null;
        StatePanel.IsVisible = selected is UmlState;
        TransitionPanel.IsVisible = selected is UmlTransition;
        SequencePanel.IsVisible = sequenceCanvas != null && selected == null;
        LifelinePanel.IsVisible = selected is UmlLifeline;
        MessagePanel.IsVisible = selected is UmlMessage;
        FragmentPanel.IsVisible = selected is UmlFragment;
        ActivityPanel.IsVisible = activityCanvas != null && selected == null;
        ActivityNodePanel.IsVisible = selected is UmlActivityNode;
        FlowPanel.IsVisible = selected is UmlActivityFlow;
        PartitionPanel.IsVisible = selected is UmlPartition;

        _updatingKind = true;
        try
        {
            ClassPanel.DataContext = classTab ? selected as UmlClass : null;
        }
        finally
        {
            _updatingKind = false;
        }
        RelationshipPanel.DataContext = classTab ? selected as UmlRelationship : null;
        StatePanel.DataContext = selected as UmlState;
        TransitionPanel.DataContext = selected as UmlTransition;
        SequencePanel.DataContext = sequenceCanvas?.Diagram;
        ActivityNodePanel.DataContext = selected as UmlActivityNode;
        FlowPanel.DataContext = selected as UmlActivityFlow;

        // Az osztályválasztó listák (kontextus, életvonal típusa) kézzel kezelt kijelöléssel.
        _updatingCombos = true;
        try
        {
            StateMachinePanel.DataContext = stateCanvas?.Machine;
            ContextClassCombo.ItemsSource = _model.Classes;
            ContextClassCombo.SelectedItem = _model.FindClass(stateCanvas?.Machine.ContextClassId);

            LifelinePanel.DataContext = selected as UmlLifeline;
            LifelineClassCombo.ItemsSource = _model.Classes;
            LifelineClassCombo.SelectedItem = _model.FindClass((selected as UmlLifeline)?.ClassId);

            ActivityPanel.DataContext = activityCanvas?.Activity;
            ActivityContextCombo.ItemsSource = _model.Classes;
            ActivityContextCombo.SelectedItem = _model.FindClass(activityCanvas?.Activity.ContextClassId);
        }
        finally
        {
            _updatingCombos = false;
        }

        // Partíció szélessége (Enterre vagy a mező elhagyásakor lép életbe)
        PartitionPanel.DataContext = selected as UmlPartition;
        if (selected is UmlPartition partition)
            PartitionWidthBox.Text = partition.Width.ToString("0", System.Globalization.CultureInfo.InvariantCulture);

        // Az üzenet nevének ajánlatai: a címzett osztályának (örökölt) műveletei
        if (selected is UmlMessage message && sequenceCanvas != null)
        {
            MessagePanel.DataContext = null;
            var target = sequenceCanvas.Diagram.FindLifeline(message.TargetId);
            var cls = _model.FindClass(target?.ClassId);
            MessageNameBox.ItemsSource = cls == null
                ? new List<string>()
                : _model.AllOperations(cls).Select(o => o.Name).Distinct().ToList();
            MessagePanel.DataContext = message;
        }
        else
        {
            MessagePanel.DataContext = null;
        }

        // A régiók választható kezdőüzenetei: a fragmens második üzenetétől az utolsóig.
        if (selected is UmlFragment fragment && sequenceCanvas != null)
        {
            var d = sequenceCanvas.Diagram;
            var range = d.RangeOf(fragment);
            var choices = new List<MessageChoice>();
            if (range != null)
                for (int i = range.Value.Start + 1; i <= range.Value.End; i++)
                    choices.Add(new MessageChoice(d.Messages[i].Id, UmlFormat.Message(d.Messages[i], i)));
            OperandsList.ItemsSource = fragment.Operands.Select(o => new OperandRow(o, choices)).ToList();
            FragmentPanel.DataContext = fragment;
        }
        else
        {
            FragmentPanel.DataContext = null;
            OperandsList.ItemsSource = null;
        }

        UpdateInfoTexts();
    }

    private static void SetComboSelection(ComboBox combo, object? item) => combo.SelectedItem = item;

    private void ContextClassCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingCombos || StateMachinePanel.DataContext is not UmlStateMachine m) return;
        if (ContextClassCombo.SelectedItem is UmlClass c) m.ContextClassId = c.Id;
    }

    private void LifelineClassCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingCombos || LifelinePanel.DataContext is not UmlLifeline l) return;
        if (LifelineClassCombo.SelectedItem is UmlClass c) l.ClassId = c.Id;
    }

    private void ActivityContextCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingCombos || ActivityPanel.DataContext is not UmlActivity a) return;
        if (ActivityContextCombo.SelectedItem is UmlClass c) a.ContextClassId = c.Id;
    }

    /// <summary>A panelek számított szövegeinek frissítése (pl. „A → B”, statisztikák).</summary>
    private void UpdateInfoTexts()
    {
        var selected = ActiveEditor.Selected;

        if (selected is UmlClass c)
        {
            AttributesLabel.Text = c.Kind == ClassKind.Enumeration ? "Literálok:" : "Attribútumok:";
            bool isInterface = c.Kind == ClassKind.Interface;
            AttributesSection.IsVisible = !isInterface || c.Attributes.Count > 0;
            InterfaceAttributeHint.IsVisible = isInterface;
            ClassErrorsText.Text = string.Join("\n", _lastIssues
                .Where(i => ReferenceEquals(i.Element, c) && i.Severity == IssueSeverity.Error)
                .Select(i => "• " + i.Message));
        }

        if (selected is UmlRelationship r)
        {
            RelationshipInfoText.Text = r.SourceId == r.TargetId
                ? $"{_model.FindClass(r.SourceId)?.Name ?? "?"}  ↺  (önmagára mutat)"
                : $"{_model.FindClass(r.SourceId)?.Name ?? "?"}  {(r.IsBidirectional && r.Kind == RelationshipKind.Association ? "⟷" : "→")}  {_model.FindClass(r.TargetId)?.Name ?? "?"}";
            RelationshipHintText.Text = $"{UmlFormat.KindName(r.Kind)}: {UmlFormat.DirectionHint(r.Kind)}";
            BidirectionalCheck.IsVisible = r.Kind == RelationshipKind.Association;
            SourceMultiplicityError.Text = Multiplicity.Error(r.SourceMultiplicity) ?? "";
            TargetMultiplicityError.Text = Multiplicity.Error(r.TargetMultiplicity) ?? "";
        }

        if (selected is UmlState s && ActiveStateCanvas is { } stateCanvas)
        {
            StateActionsPanel.IsVisible = s.Kind == StateKind.State;
            var machine = stateCanvas.Machine;
            var parent = machine.ParentOf(s);
            var children = machine.ChildrenOf(s).Count();
            StateParentText.Text = (parent == null ? "Legfelső szintű állapot." : $"Szülő (összetett állapot): {parent.Name}.") +
                                   (s.Kind == StateKind.State && children > 0 ? $" Összetett állapot, {children} közvetlen alállapottal." : "");
            DetachStateButton.IsVisible = parent != null;
            StateVerticalCheck.IsVisible = s.Kind is StateKind.Fork or StateKind.Join;
            StateRegionsPanel.IsVisible = s.Kind == StateKind.State;
            StateRegionsText.Text = $"Párhuzamos régiók: {s.RegionCount}";
            if (parent != null && parent.RegionCount > 1 && !UmlStateMachine.IsConnectionPoint(s))
                StateParentText.Text += $" ({machine.RegionOf(s) + 1}. régió)";
        }

        if (selected is UmlTransition t && ActiveStateCanvas is { } canvas)
            TransitionInfoText.Text = $"{canvas.Machine.FindState(t.SourceId)?.Name ?? "?"}  →  {canvas.Machine.FindState(t.TargetId)?.Name ?? "?"}";

        if (selected is UmlMessage msg && ActiveSequenceCanvas is { } msc)
        {
            var d = msc.Diagram;
            MessageInfoText.Text = UmlFormat.MessageWithEnds(msg, d.IndexOf(msg.Id), d, _model);
            MessageNameLabel.Text = msg.Kind switch
            {
                MessageKind.Reply => "Visszaadott érték:",
                MessageKind.Destroy => "Név (nem jelenik meg):",
                _ => "Művelet neve:"
            };
        }

        if (selected is UmlFragment frag && ActiveSequenceCanvas is { } fsc)
        {
            var range = fsc.Diagram.RangeOf(frag);
            FragmentInfoText.Text = range == null
                ? "Hiányzó első vagy utolsó üzenet."
                : $"Keretbe foglalt üzenetek: {range.Value.Start + 1}–{range.Value.End + 1}.";
            OperandsHintText.Text = frag.Kind switch
            {
                FragmentKind.Alt => "Alt: minden régió egy-egy ág saját feltétellel (if / else if / else); az utolsó jellemzően [else]. A régiókat szaggatott vonal választja el.",
                FragmentKind.Par => "Par: a régiók egymással párhuzamosan futnak (feltétel nélkül).",
                _ => $"A(z) {UmlFormat.Keyword(frag.Kind)} fragmensnek az UML szerint egy régiója van; további régiót alt vagy par esetén adj hozzá."
            };
        }

        if (ActiveActivityCanvas is { } ac)
        {
            var act = ac.Activity;
            ActivityStatsText.Text =
                $"{act.Nodes.Count(x => x.Kind == ActivityNodeKind.Action)} akció, {act.Nodes.Count} csomópont, " +
                $"{act.Flows.Count} folyam, {act.Partitions.Count} sáv.";

            if (selected is UmlActivityFlow flow)
                FlowInfoText.Text = $"{act.FindNode(flow.SourceId)?.Name ?? "?"}  →  {act.FindNode(flow.TargetId)?.Name ?? "?"}";

            if (selected is UmlActivityNode node)
            {
                var lane = act.PartitionAt(node.X + 10);
                ActivityNodeInfoText.Text = lane == null ? "Nincs sávban." : $"Sáv: {lane.Name}";
                ActivityVerticalCheck.IsVisible = node.Kind is ActivityNodeKind.Fork or ActivityNodeKind.Join;
            }
        }

        if (ActiveSequenceCanvas is { } qc)
        {
            var d = qc.Diagram;
            SequenceStatsText.Text = $"{d.Lifelines.Count} életvonal, {d.Messages.Count} üzenet, {d.Fragments.Count} fragmens.";
        }

        if (ActiveStateCanvas is { } sc)
        {
            var m = sc.Machine;
            StateMachineStatsText.Text =
                $"{m.States.Count(x => x.Kind == StateKind.State)} állapot, {m.States.Count(x => x.Kind == StateKind.Choice)} döntési pont, " +
                $"{m.Transitions.Count} átmenet.";
        }

        int classes = _model.Classes.Count(x => x.Kind is ClassKind.Class or ClassKind.AbstractClass);
        int interfaces = _model.Classes.Count(x => x.Kind == ClassKind.Interface);
        int enums = _model.Classes.Count(x => x.Kind == ClassKind.Enumeration);
        ModelStatsText.Text = $"{classes} osztály, {interfaces} interfész, {enums} felsorolás, " +
                              $"{_model.Relationships.Count} kapcsolat, {_model.StateMachines.Count} állapotgép, " +
                              $"{_model.SequenceDiagrams.Count} szekvenciadiagram, {_model.Activities.Count} aktivitásdiagram.";
    }

    private void FocusLater(TextBox box)
    {
        // A panel épp most vált láthatóvá: a fókuszt az elrendezés után adjuk át.
        Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.SelectAll();
        }, DispatcherPriority.Input);
    }

    /// <summary>A típusajánló listák frissítése (szerkesztés közben csak bővítjük őket).</summary>
    private void UpdateTypeSuggestions(bool rebuild)
    {
        void Update(ObservableCollection<string> target, List<string> items)
        {
            if (rebuild) target.Clear();
            foreach (var item in items.Where(i => !target.Contains(i))) target.Add(item);
        }
        Update(TypeSuggestions, TypeChecker.Suggestions(_model, includeVoid: false));
        Update(ReturnTypeSuggestions, TypeChecker.Suggestions(_model, includeVoid: true));
    }

    /// <summary>Osztály interfésszé alakítása: az attribútumokat törölni kell (interfésznek nem lehet attribútuma).</summary>
    private async void ClassKind_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // Csak a felhasználó saját választására reagálunk (nem arra, hogy másik osztályt jelöltünk ki).
        if (_updatingKind || !_initialized) return;
        if (ClassPanel.DataContext is not UmlClass c || e.AddedItems.Count == 0 || e.AddedItems[0] is not ClassKind newKind) return;
        if (newKind != ClassKind.Interface || c.Attributes.Count == 0) return;

        var oldKind = e.RemovedItems.Count > 0 && e.RemovedItems[0] is ClassKind removed ? removed : ClassKind.Class;

        // Amíg a kérdés nyitva van, marad a régi fajta.
        _updatingKind = true;
        c.Kind = oldKind;
        Dispatcher.UIThread.Post(() =>
        {
            ClassKindCombo.SelectedItem = oldKind;
            _updatingKind = false;
        });

        bool yes = await Dialogs.Confirm(this, "Interfésszé alakítás",
            $"Interfésznek nem lehet attribútuma. A(z) „{c.Name}” {c.Attributes.Count} attribútumát " +
            $"({string.Join(", ", c.Attributes.Select(a => a.Name))}) törölni kell az átalakításhoz.\n\n" +
            "Törlöd az attribútumokat, és interfész lesz belőle?");

        if (yes)
        {
            _updatingKind = true;
            try
            {
                c.Attributes.Clear();
                c.Kind = ClassKind.Interface;
                ClassKindCombo.SelectedItem = ClassKind.Interface;
            }
            finally
            {
                _updatingKind = false;
            }
            StatusText.Text = $"„{c.Name}” interfész lett; az attribútumai törlődtek (Ctrl+Z: visszavonás).";
        }
        UpdateInfoTexts();
    }

    private void ReverseRelationship_Click(object? sender, RoutedEventArgs e)
    {
        if (DiagramView.Selected is not UmlRelationship r) return;
        (r.SourceId, r.TargetId) = (r.TargetId, r.SourceId);
        (r.SourceMultiplicity, r.TargetMultiplicity) = (r.TargetMultiplicity, r.SourceMultiplicity);
        UpdateInfoTexts();
    }

    private void ReverseTransition_Click(object? sender, RoutedEventArgs e)
    {
        if (ActiveEditor.Selected is not UmlTransition t) return;
        (t.SourceId, t.TargetId) = (t.TargetId, t.SourceId);
        UpdateInfoTexts();
    }

    // ================================================================ modellböngésző

    private static readonly IBrush DimBrush = new SolidColorBrush(Color.FromRgb(0x69, 0x69, 0x69));

    private void RefreshTree()
    {
        _updatingTree = true;
        try
        {
            ModelTree.Items.Clear();

            var root = new TreeViewItem { Header = $"Modell: {_model.Name}", IsExpanded = true, FontWeight = FontWeight.SemiBold };

            var classesNode = new TreeViewItem { Header = $"Osztályok ({_model.Classes.Count})", IsExpanded = true, FontWeight = FontWeight.Normal };
            foreach (var c in _model.Classes.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var stereotype = UmlFormat.Stereotype(c.Kind);
                var item = ExpandableItem(stereotype == null ? c.Name : $"{c.Name}  {stereotype}", c, c.Id);
                if (c.Kind is ClassKind.AbstractClass or ClassKind.Interface) item.FontStyle = FontStyle.Italic;
                foreach (var a in c.Attributes)
                    item.Items.Add(new TreeViewItem { Header = UmlFormat.Attribute(a, c.Kind), Tag = c, FontStyle = FontStyle.Normal });
                foreach (var o in c.Operations)
                    item.Items.Add(new TreeViewItem { Header = UmlFormat.Operation(o), Tag = c, FontStyle = FontStyle.Normal });
                classesNode.Items.Add(item);
            }

            var relationshipsNode = ExpandableItem($"Kapcsolatok ({_model.Relationships.Count})", "relationships", "#relationships");
            relationshipsNode.FontWeight = FontWeight.Normal;
            foreach (var r in _model.Relationships)
                relationshipsNode.Items.Add(new TreeViewItem { Header = UmlFormat.Relationship(r, _model), Tag = r });

            var machinesNode = new TreeViewItem { Header = $"Állapotgépek ({_model.StateMachines.Count})", IsExpanded = true, FontWeight = FontWeight.Normal };
            foreach (var m in _model.StateMachines)
            {
                var context = _model.FindClass(m.ContextClassId);
                var item = ExpandableItem(context == null ? m.Name : $"{m.Name}  ({context.Name})", m, m.Id);
                AddStateNodes(item, m, null, new HashSet<string>());
                foreach (var t in m.Transitions)
                    item.Items.Add(new TreeViewItem { Header = UmlFormat.Transition(t, m), Tag = t, Foreground = DimBrush });
                machinesNode.Items.Add(item);
            }

            var sequencesNode = new TreeViewItem { Header = $"Szekvenciadiagramok ({_model.SequenceDiagrams.Count})", IsExpanded = true, FontWeight = FontWeight.Normal };
            foreach (var d in _model.SequenceDiagrams)
            {
                var item = ExpandableItem(d.Name, d, d.Id);
                foreach (var l in d.Lifelines)
                    item.Items.Add(new TreeViewItem { Header = UmlFormat.Lifeline(l, _model), Tag = l });
                for (int i = 0; i < d.Messages.Count; i++)
                    item.Items.Add(new TreeViewItem { Header = UmlFormat.Message(d.Messages[i], i), Tag = d.Messages[i], Foreground = DimBrush });
                foreach (var f in d.Fragments)
                    item.Items.Add(new TreeViewItem
                    {
                        Header = string.IsNullOrWhiteSpace(f.Condition) ? UmlFormat.Keyword(f.Kind) : $"{UmlFormat.Keyword(f.Kind)} [{f.Condition}]",
                        Tag = f,
                        FontStyle = FontStyle.Italic
                    });
                sequencesNode.Items.Add(item);
            }

            var activitiesNode = new TreeViewItem { Header = $"Aktivitásdiagramok ({_model.Activities.Count})", IsExpanded = true, FontWeight = FontWeight.Normal };
            foreach (var a in _model.Activities)
            {
                var context = _model.FindClass(a.ContextClassId);
                var item = ExpandableItem(context == null ? a.Name : $"{a.Name}  ({context.Name})", a, a.Id);
                foreach (var p in a.Partitions)
                    item.Items.Add(new TreeViewItem { Header = $"Sáv: {p.Name}", Tag = p, FontStyle = FontStyle.Italic });
                foreach (var n in a.Nodes)
                    item.Items.Add(new TreeViewItem { Header = UmlFormat.ActivityNode(n), Tag = n });
                foreach (var f in a.Flows)
                    item.Items.Add(new TreeViewItem { Header = UmlFormat.Flow(f, a), Tag = f, Foreground = DimBrush });
                activitiesNode.Items.Add(item);
            }

            root.Items.Add(classesNode);
            root.Items.Add(relationshipsNode);
            root.Items.Add(machinesNode);
            root.Items.Add(sequencesNode);
            root.Items.Add(activitiesNode);
            ModelTree.Items.Add(root);
        }
        finally
        {
            _updatingTree = false;
        }
    }

    private void AddStateNodes(TreeViewItem parentItem, UmlStateMachine machine, UmlState? parent, HashSet<string> visited)
    {
        foreach (var s in machine.ChildrenOf(parent))
        {
            if (!visited.Add(s.Id)) continue;
            var header = s.Kind == StateKind.State ? s.Name : $"{s.Name}  – {UmlFormat.KindName(s.Kind).ToLowerInvariant()}";
            if (machine.IsComposite(s))
            {
                var node = ExpandableItem(header, s, s.Id);
                node.FontWeight = FontWeight.SemiBold;
                AddStateNodes(node, machine, s, visited);
                parentItem.Items.Add(node);
            }
            else
            {
                parentItem.Items.Add(new TreeViewItem { Header = header, Tag = s, FontWeight = FontWeight.Normal });
            }
        }
    }

    /// <summary>Fa-elem, amelynek a kinyitott/becsukott állapota az újraépítések között megmarad.</summary>
    private TreeViewItem ExpandableItem(string header, object tag, string id)
    {
        var item = new TreeViewItem { Header = header, Tag = tag, IsExpanded = _expandedIds.Contains(id) };
        item.PropertyChanged += (_, e) =>
        {
            if (_updatingTree || e.Property != TreeViewItem.IsExpandedProperty) return;
            if (item.IsExpanded) _expandedIds.Add(id);
            else _expandedIds.Remove(id);
        };
        return item;
    }

    private void ModelTree_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingTree || ModelTree.SelectedItem is not TreeViewItem item) return;
        NavigateTo(item.Tag);
    }

    private void NavigateTo(object? element)
    {
        switch (element)
        {
            case UmlClass or UmlRelationship:
                EditorTabs.SelectedItem = ClassDiagramTab;
                DiagramView.Select(element);
                break;
            case UmlStateMachine or UmlSequenceDiagram or UmlActivity:
                ActivateDocumentTab(element)?.Select(null);
                break;
            case UmlActivityNode or UmlActivityFlow or UmlPartition:
                var activityOwner = _model.FindOwnerActivity(element);
                if (activityOwner != null) ActivateDocumentTab(activityOwner)?.Select(element);
                break;
            case UmlState or UmlTransition:
                var machine = _model.FindOwnerMachine(element);
                if (machine != null) ActivateDocumentTab(machine)?.Select(element);
                break;
            case UmlLifeline or UmlMessage or UmlFragment:
                var sequence = _model.FindOwnerSequence(element);
                if (sequence != null) ActivateDocumentTab(sequence)?.Select(element);
                break;
            case string:
                break; // csoportcsomópont (pl. „Kapcsolatok”)
            default:
                ActiveEditor.Select(null);
                break;
        }
    }

    // ================================================================ ellenőrzés

    private List<ValidationIssue> RunValidation()
    {
        var issues = ModelValidator.Validate(_model);
        _lastIssues = issues;
        AuditList.ItemsSource = issues;
        int errors = issues.Count(i => i.Severity == IssueSeverity.Error);
        int warnings = issues.Count - errors;
        AuditHeader.Text = issues.Count == 0
            ? "Ellenőrzés (audit) – nincs hiba ✓"
            : $"Ellenőrzés (audit) – {errors} hiba, {warnings} figyelmeztetés";
        AuditHeader.Foreground = errors > 0 ? Brushes.DarkRed : Brushes.Black;
        return issues;
    }

    private void Validate_Click(object? sender, RoutedEventArgs e)
    {
        FlushPendingChanges();
        var issues = RunValidation();
        StatusText.Text = issues.Count == 0 ? "A modell rendben van." : $"Az ellenőrzés {issues.Count} találatot adott.";
    }

    private void AuditList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (AuditList.SelectedItem is ValidationIssue { Element: { } element })
            NavigateTo(element);
    }

    // ================================================================ osztálydiagram eszköztár

    private void Mode_Checked(object? sender, RoutedEventArgs e)
    {
        if (!_initialized || sender is not RadioButton { IsChecked: true, Tag: string tag }) return;

        var parts = tag.Split(':');
        switch (parts[0])
        {
            case "Class":
                DiagramView.StartAddClass(Enum.Parse<ClassKind>(parts[1]));
                break;
            case "Rel":
                DiagramView.StartAddRelationship(Enum.Parse<RelationshipKind>(parts[1]));
                break;
            case "Rel2":
                DiagramView.StartAddRelationship(Enum.Parse<RelationshipKind>(parts[1]), bidirectional: true);
                break;
            default:
                DiagramView.SetSelectMode();
                break;
        }
        DiagramView.Focus();
    }

    // ================================================================ fájlműveletek

    private async void New_Click(object? sender, RoutedEventArgs e) => await NewModel();
    private async void Open_Click(object? sender, RoutedEventArgs e) => await OpenModel();
    private async void Save_Click(object? sender, RoutedEventArgs e) => await SaveModel();
    private async void SaveAs_Click(object? sender, RoutedEventArgs e) => await SaveModelAs();
    private void Exit_Click(object? sender, RoutedEventArgs e) => Close();

    private async Task NewModel()
    {
        if (!await ConfirmDiscardChanges()) return;
        SetModel(new UmlModel(), resetUndo: true);
        _filePath = null;
        _dirty = false;
        UpdateTitle();
        StatusText.Text = "Új, üres modell.";
    }

    private async Task OpenModel()
    {
        if (!await ConfirmDiscardChanges()) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Modell megnyitása",
            AllowMultiple = false,
            FileTypeFilter = new[] { ModelFileType, JsonFileType, FilePickerFileTypes.All }
        });
        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (path == null) return;
        try
        {
            SetModel(ModelSerializer.Load(path), resetUndo: true);
            _filePath = path;
            _dirty = false;
            UpdateTitle();
            StatusText.Text = $"Megnyitva: {path}";
        }
        catch (Exception ex)
        {
            await ShowError("A fájl nem nyitható meg", ex);
        }
    }

    private async Task<bool> SaveModel()
    {
        if (_filePath == null) return await SaveModelAs();
        FlushPendingChanges();
        try
        {
            ModelSerializer.Save(_model, _filePath);
            _dirty = false;
            UpdateTitle();
            StatusText.Text = $"Mentve: {_filePath}";
            return true;
        }
        catch (Exception ex)
        {
            await ShowError("A mentés nem sikerült", ex);
            return false;
        }
    }

    private async Task<bool> SaveModelAs()
    {
        var path = await PickSavePath("Modell mentése", CSharpNames.ToIdentifier(_model.Name, "modell") + ".umlm", "umlm", ModelFileType, JsonFileType);
        if (path == null) return false;
        _filePath = path;
        return await SaveModel();
    }

    private async Task<string?> PickSavePath(string title, string suggestedName, string extension, params FilePickerFileType[] types)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            FileTypeChoices = types,
            ShowOverwritePrompt = true
        });
        return file?.TryGetLocalPath();
    }

    /// <summary>Nem mentett változásnál rákérdez. Igaz, ha folytatható a művelet.</summary>
    private async Task<bool> ConfirmDiscardChanges()
    {
        if (!_dirty) return true;
        var answer = await Dialogs.Show(this, "UML Modeler", "A modell nem mentett változásokat tartalmaz. Menti most?",
            DialogButtons.YesNoCancel);
        return answer switch
        {
            DialogResult.Yes => await SaveModel(),
            DialogResult.No => true,
            _ => false
        };
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed || !_dirty) return;
        // A kérdés aszinkron, ezért most megállítjuk a bezárást, és válasz után újra próbáljuk.
        e.Cancel = true;
        Dispatcher.UIThread.Post(async () =>
        {
            if (!await ConfirmDiscardChanges()) return;
            _closeConfirmed = true;
            Close();
        });
    }

    private async void ExportPng_Click(object? sender, RoutedEventArgs e)
    {
        var baseName = ActiveStateCanvas?.Machine.Name ?? _model.Name;
        var path = await PickSavePath("Az aktív diagram exportálása", CSharpNames.ToIdentifier(baseName, "diagram") + ".png", "png", PngFileType);
        if (path == null) return;
        try
        {
            ActiveEditor.ExportPng(path);
            UpdatePropertyPanel();
            StatusText.Text = $"Diagram exportálva: {path}";
        }
        catch (Exception ex)
        {
            await ShowError("A kép exportálása nem sikerült", ex);
        }
    }

    private async void ExportXmi_Click(object? sender, RoutedEventArgs e)
    {
        FlushPendingChanges();
        var path = await PickSavePath("Exportálás XMI formátumba", CSharpNames.ToIdentifier(_model.Name, "modell") + ".xmi", "xmi", XmiFileType);
        if (path == null) return;
        try
        {
            XmiExporter.Export(_model, path);
            StatusText.Text = $"XMI exportálva: {path}";
        }
        catch (Exception ex)
        {
            await ShowError("Az XMI exportálása nem sikerült", ex);
        }
    }

    // ================================================================ kódgenerálás

    private void PreviewCode_Click(object? sender, RoutedEventArgs e) => PreviewCode();

    private async void PreviewCode()
    {
        FlushPendingChanges();
        if (ActiveStateCanvas is { } stateCanvas)
        {
            var m = stateCanvas.Machine;
            ShowCodeWindow($"C# kód – {m.Name}.cs", StateMachineCodeGenerator.Generate(_model, m));
            return;
        }
        if (ActiveSequenceCanvas != null)
        {
            await Dialogs.ShowMessage(this, "C# kód előnézete",
                "Szekvenciadiagramból nem generálunk kódot. Az ellenőrzés viszont figyeli, hogy az üzenetek " +
                "létező műveletek-e a címzett osztályában.");
            return;
        }
        if (ActiveActivityCanvas != null)
        {
            await Dialogs.ShowMessage(this, "C# kód előnézete",
                "Aktivitásdiagramból nem generálunk kódot. Az ellenőrzés (F7) viszont jelzi a hiányzó " +
                "feltételeket, zsákutcákat és elérhetetlen csomópontokat.");
            return;
        }
        if (DiagramView.Selected is not UmlClass c)
        {
            await Dialogs.ShowMessage(this, "C# kód előnézete", "Jelölj ki egy osztályt a diagramon, vagy nyiss meg egy állapotgép fület.");
            return;
        }
        ShowCodeWindow($"C# kód – {c.Name}.cs", CSharpCodeGenerator.Generate(_model, c));
    }

    private void ShowCodeWindow(string title, string code)
    {
        var box = new TextBox
        {
            Text = code,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, Liberation Mono, monospace"),
            FontSize = 13,
            Padding = new Thickness(8),
            BorderThickness = new Thickness(0)
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);

        var window = new Window
        {
            Title = title,
            Width = 780,
            Height = 640,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = box
        };
        window.Show(this);
    }

    private async void GenerateCode_Click(object? sender, RoutedEventArgs e)
    {
        FlushPendingChanges();
        var issues = RunValidation();
        if (issues.Any(i => i.Severity == IssueSeverity.Error) &&
            !await Dialogs.Confirm(this, "C# kód generálása",
                "A modell hibákat tartalmaz (lásd az Ellenőrzés panelt), a generált kód valószínűleg nem fordul le.\n\nFolytatod?"))
            return;

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Válaszd ki a cél mappát a generált .cs fájloknak",
            AllowMultiple = false
        });
        var folder = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        if (folder == null) return;
        try
        {
            int count = CSharpCodeGenerator.GenerateAll(_model, folder);
            StatusText.Text = $"{count} C# fájl generálva ide: {folder}";
            await Dialogs.ShowMessage(this, "C# kód generálása", $"{count} fájl elkészült (osztályok és állapotgépek):\n{folder}");
        }
        catch (Exception ex)
        {
            await ShowError("A kódgenerálás nem sikerült", ex);
        }
    }

    // ================================================================ egyéb parancsok

    private void Undo_Click(object? sender, RoutedEventArgs e) => DoUndo();
    private void Redo_Click(object? sender, RoutedEventArgs e) => DoRedo();
    private void Delete_Click(object? sender, RoutedEventArgs e) => ActiveEditor.DeleteSelected();

    private void Help_Click(object? sender, RoutedEventArgs e) => ShowHelp();

    private void ShowHelp()
    {
        _ = Dialogs.ShowMessage(this, "Használat",
            "OSZTÁLYDIAGRAM\n" +
            "Új elem: válaszd ki a fül eszköztárán (Osztály, Interfész…), majd kattints a diagramra.\n" +
            "Új kapcsolat: válaszd ki a fajtáját, kattints a forrás-, majd a cél osztályra.\n" +
            "Attribútum, művelet: „+ Attribútum” / „+ Művelet”, törlés a sor „✕” gombjával.\n\n" +
            "ÁLLAPOTGÉP\n" +
            "Új állapotgép: „+ Állapotgép” gomb (Ctrl+T). Ha előtte kijelölsz egy osztályt, ahhoz tartozik.\n" +
            "Átmenet: kattints a forrás-, majd a célállapotra (önmagára is lehet).\n" +
            "Felirat: esemény [feltétel] / akció – a jobb oldali panelen adható meg.\n\n" +
            "SZEKVENCIADIAGRAM\n" +
            "Új szekvenciadiagram: „+ Szekvencia” gomb (Ctrl+E).\n" +
            "Üzenet: kattints a küldő életvonalra a kívánt magasságban, majd a címzettre.\n" +
            "Fragmens (alt, opt, loop, par): kattints az első, majd az utolsó üzenetre.\n\n" +
            "AKTIVITÁSDIAGRAM\n" +
            "Új aktivitásdiagram: „+ Aktivitás” gomb (Ctrl+R).\n" +
            "Csomópontok, események, folyamok és sávok a fül eszköztárán.\n\n" +
            "KÖZÖS\n" +
            "Mozgatás: húzás egérrel. Szerkesztés: jobb oldali panel (dupla kattintás: átnevezés).\n" +
            "Törlés: jelöld ki az elemet, majd Delete vagy a „✕ Törlés” gomb. Mégse: Esc.\n" +
            "Gyorsbillentyűk: Ctrl+N/O/S, Ctrl+Z/Y, Ctrl+T, Ctrl+E, Ctrl+R, F5 – kód, F7 – ellenőrzés, F1 – súgó.");
    }

    private void About_Click(object? sender, RoutedEventArgs e)
    {
        _ = Dialogs.ShowMessage(this, "Névjegy",
            "UML Modeler 0.7\n\nUML osztály-, állapotgép-, szekvencia- és aktivitásdiagram-szerkesztő\nC# kódgenerálással, " +
            "a Modelio nyílt forrású modellező eszköz mintájára.\n\n.NET 8 / Avalonia UI (Windows, Linux, macOS)");
    }

    private void Window_PreviewKeyDown(object? sender, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        bool inTextBox = FocusManager?.GetFocusedElement() is TextBox;

        if (ctrl && e.Key == Key.S) { _ = SaveModel(); e.Handled = true; }
        else if (ctrl && e.Key == Key.O) { _ = OpenModel(); e.Handled = true; }
        else if (ctrl && e.Key == Key.N) { _ = NewModel(); e.Handled = true; }
        else if (ctrl && e.Key == Key.T) { NewStateMachine(); e.Handled = true; }
        else if (ctrl && e.Key == Key.E) { NewSequence(); e.Handled = true; }
        else if (ctrl && e.Key == Key.R) { NewActivity(); e.Handled = true; }
        else if (ctrl && e.Key == Key.Z && !inTextBox) { DoUndo(); e.Handled = true; }
        else if (ctrl && e.Key == Key.Y && !inTextBox) { DoRedo(); e.Handled = true; }
        else if (e.Key == Key.F1) { ShowHelp(); e.Handled = true; }
        else if (e.Key == Key.F5) { PreviewCode(); e.Handled = true; }
        else if (e.Key == Key.F7) { Validate_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key == Key.Escape && ActiveEditor.IsCreating)
        {
            ActiveEditor.CancelMode();
            e.Handled = true;
        }
    }

    private Task ShowError(string title, Exception ex) => Dialogs.ShowMessage(this, title, ex.Message);
}

/// <summary>Egy üzenet a legördülő listákban (a régiók kezdőüzenetének kiválasztásához).</summary>
public sealed record MessageChoice(string Id, string Label);

/// <summary>Egy fragmensrégió sora a tulajdonságpanelen (a kezdőüzenet választható listával).</summary>
public sealed class OperandRow : INotifyPropertyChanged
{
    public OperandRow(UmlOperand operand, List<MessageChoice> choices)
    {
        Operand = operand;
        Choices = choices;
    }

    public UmlOperand Operand { get; }
    public List<MessageChoice> Choices { get; }

    public MessageChoice? SelectedChoice
    {
        get => Choices.FirstOrDefault(c => c.Id == Operand.StartMessageId);
        set
        {
            if (value == null || value.Id == Operand.StartMessageId) return;
            Operand.StartMessageId = value.Id;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedChoice)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
