using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UmlModeler.Core;
using Shapes = System.Windows.Shapes;

namespace UmlModeler.Diagramming;

/// <summary>
/// Egy állapotgép diagramjának rajzfelülete (külön fülön jelenik meg).
/// Támogatja az összetett (egymásba ágyazott) állapotokat, az előzmény-pszeudoállapotokat,
/// a szintek közötti átmeneteket és a derékszögű vonalvezetést.
/// </summary>
public class StateDiagramCanvas : Canvas, IDiagramEditor
{
    private enum StateEditorMode { Select, AddState, AddTransition }

    private enum LabelAnchor { Center, Left }

    /// <summary>A kijelölt állapot jobb alsó sarkában lévő átméretező fogantyú jelölője.</summary>
    private sealed class ResizeHandle
    {
        public ResizeHandle(UmlState state) => State = state;
        public UmlState State { get; }
    }

    private const double GridSize = 10;
    private const double CompositePadding = 20;
    private const int TransitionZIndex = 100;

    private static readonly Brush SelectionBrush = Freeze(new SolidColorBrush(Color.FromRgb(0, 120, 215)));
    private static readonly Brush SourceBrush = Brushes.OrangeRed;
    private static readonly Brush StateFill = Freeze(new SolidColorBrush(Color.FromRgb(213, 226, 245)));
    private static readonly Brush CompositeFill = Freeze(new SolidColorBrush(Color.FromRgb(226, 235, 249)));
    private static readonly Brush StateStroke = Freeze(new SolidColorBrush(Color.FromRgb(70, 90, 140)));
    private static readonly Brush LabelBackground = Freeze(new SolidColorBrush(Color.FromArgb(225, 255, 255, 255)));

    private readonly Dictionary<string, Rect> _bounds = new();

    /// <summary>Összetett állapotonként a régióelválasztó vonalak abszolút y koordinátái.</summary>
    private readonly Dictionary<string, List<double>> _regionSeparators = new();
    private StateEditorMode _mode = StateEditorMode.Select;
    private StateKind _newStateKind;
    private UmlState? _transitionSource;
    private Shapes.Line? _rubberBand;

    // Húzás: az állapot és az összes alállapota együtt mozog.
    private UmlState? _dragging;
    private Point _dragStart;
    private Dictionary<string, Point> _dragOrigins = new();
    private HashSet<string> _dragSubtree = new();

    // Átméretezés
    private UmlState? _resizing;

    public StateDiagramCanvas(UmlStateMachine machine)
    {
        Machine = machine;
        Background = DiagramCanvas.GridBrush;
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Width = 1600;
        Height = 1000;
        Redraw();
    }

    /// <summary>A megjelenített állapotgép.</summary>
    public UmlStateMachine Machine { get; }

    public object? Selected { get; private set; }

    public bool IsCreating => _mode != StateEditorMode.Select;

    public event EventHandler? SelectionChanged;
    public event EventHandler? ModeReset;
    public event EventHandler<UmlState>? StateDoubleClicked;
    public event Action<string>? StatusMessage;

    // ------------------------------------------------------------------ módok

    public void StartAddState(StateKind kind)
    {
        _mode = StateEditorMode.AddState;
        _newStateKind = kind;
        _transitionSource = null;
        Cursor = Cursors.Cross;
        var where = kind is StateKind.ShallowHistory or StateKind.DeepHistory or StateKind.EntryPoint or StateKind.ExitPoint
            ? "kattints egy összetett állapot belsejébe (belépési/kilépési pontnál a szélére)"
            : "kattints a diagramra (egy állapot belsejébe kattintva alállapot lesz belőle)";
        StatusMessage?.Invoke($"Új {UmlFormat.KindName(kind).ToLowerInvariant()}: {where}. (Esc: mégse)");
        Redraw();
    }

    public void StartAddTransition()
    {
        _mode = StateEditorMode.AddTransition;
        _transitionSource = null;
        Cursor = Cursors.Cross;
        StatusMessage?.Invoke("Átmenet: kattints a FORRÁS állapotra. (Esc: mégse)");
        Redraw();
    }

    public void SetSelectMode()
    {
        if (_mode == StateEditorMode.Select && _transitionSource == null) return;
        _mode = StateEditorMode.Select;
        _transitionSource = null;
        Cursor = null;
        Redraw();
    }

    public void CancelMode()
    {
        bool wasCreating = IsCreating;
        FinishCreation();
        Redraw();
        if (wasCreating) StatusMessage?.Invoke("Létrehozás megszakítva.");
    }

    private void FinishCreation()
    {
        _mode = StateEditorMode.Select;
        _transitionSource = null;
        Cursor = null;
        ModeReset?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------- kijelölés, törlés

    public void Select(object? item)
    {
        Selected = item;
        Redraw();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        if (item is UmlState s && _bounds.TryGetValue(s.Id, out var rect))
            BringIntoView(rect);
    }

    public void DeleteSelected()
    {
        switch (Selected)
        {
            case UmlState s:
                int children = Machine.Descendants(s).Count();
                Machine.RemoveState(s);
                StatusMessage?.Invoke(children > 0
                    ? $"„{s.Name}” törölve a(z) {children} alállapotával együtt."
                    : $"„{s.Name}” törölve.");
                break;
            case UmlTransition t:
                Machine.Transitions.Remove(t);
                StatusMessage?.Invoke("Átmenet törölve.");
                break;
            default:
                return;
        }
        Select(null);
    }

    // ------------------------------------------------------------- rajzolás

    public void Redraw()
    {
        Children.Clear();
        _bounds.Clear();
        _regionSeparators.Clear();
        _rubberBand = null;

        // 1. Állapotok a hierarchia szerint (a szülő mérete a gyerekeitől függ)
        var visited = new HashSet<string>();
        foreach (var s in Machine.ChildrenOf(null).ToList())
            LayoutState(s, 0, visited);
        foreach (var s in Machine.States.Where(s => !visited.Contains(s.Id)).ToList())
            LayoutState(s, 0, visited); // hibás (körkörös) hierarchia esetére

        // 2. Két állapot közötti átmenetek: az azonos párhoz tartozókat széthúzzuk
        foreach (var group in Machine.Transitions.Where(t => t.SourceId != t.TargetId).GroupBy(PairKey))
        {
            var list = group.ToList();
            for (int i = 0; i < list.Count; i++)
                DrawTransition(list[i], (i - (list.Count - 1) / 2.0) * 16);
        }

        // 3. Önmagába visszatérő átmenetek: hurokként
        foreach (var group in Machine.Transitions.Where(t => t.SourceId == t.TargetId).GroupBy(t => t.SourceId))
        {
            int i = 0;
            foreach (var t in group) DrawSelfTransition(t, i++);
        }

        // 4. Átméretező fogantyú a kijelölt normál állapoton
        if (Selected is UmlState sel && sel.Kind == StateKind.State && _bounds.TryGetValue(sel.Id, out var sr))
        {
            var handle = new Shapes.Rectangle
            {
                Width = 9, Height = 9,
                Fill = SelectionBrush,
                Tag = new ResizeHandle(sel),
                Cursor = Cursors.SizeNWSE,
                ToolTip = "Húzd az átméretezéshez"
            };
            SetLeft(handle, sr.Right - 6);
            SetTop(handle, sr.Bottom - 6);
            AddShape(handle, 300);
        }

        double right = _bounds.Values.Select(b => b.Right).DefaultIfEmpty(0).Max();
        double bottom = _bounds.Values.Select(b => b.Bottom).DefaultIfEmpty(0).Max();
        Width = Math.Max(1600, right + 400);
        Height = Math.Max(1000, bottom + 400);
    }

    /// <summary>Elhelyezi az állapotot (és rekurzívan az alállapotait); visszaadja a befoglaló téglalapját.</summary>
    private Rect LayoutState(UmlState s, int depth, HashSet<string> visited)
    {
        if (!visited.Add(s.Id)) return _bounds.TryGetValue(s.Id, out var known) ? known : Rect.Empty;

        var children = s.Kind == StateKind.State ? Machine.ChildrenOf(s).ToList() : new List<UmlState>();
        bool composite = Machine.IsComposite(s);

        var visual = BuildStateVisual(s, composite);
        visual.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var natural = visual.DesiredSize;

        var rect = s.Kind == StateKind.State
            ? new Rect(s.X, s.Y, Math.Max(natural.Width, s.Width), Math.Max(natural.Height, s.Height))
            : new Rect(s.X, s.Y, natural.Width, natural.Height);

        List<double>? separators = null;
        if (composite)
        {
            double header = natural.Height;
            int regionCount = Math.Max(1, s.RegionCount);

            // A gyerekek elhelyezése régiónként; a belépési/kilépési pontok a határon ülnek, nem nyújtják a dobozt.
            var regionBounds = new Rect?[regionCount];
            foreach (var child in children)
            {
                var cr = LayoutState(child, depth + 1, visited);
                if (cr.IsEmpty || _dragSubtree.Contains(child.Id) || UmlStateMachine.IsConnectionPoint(child)) continue;
                int r = Machine.RegionOf(child);
                // A fejléc mindig a gyerekek fölött maradjon: szükség esetén a doboz felfelé nő.
                rect.Union(new Point(cr.Left - CompositePadding, cr.Top - header - 8));
                var padded = new Rect(cr.X - CompositePadding, cr.Y - 10, cr.Width + 2 * CompositePadding, cr.Height + 20);
                regionBounds[r] = regionBounds[r] is { } existing ? Rect.Union(existing, padded) : padded;
            }

            // Régiósávok egymás alatt; az üres régió egy 70 képpontos sávot kap.
            double cursor = rect.Y + header + 4;
            var bands = new List<(double Top, double Bottom)>();
            for (int r = 0; r < regionCount; r++)
            {
                double top, bottom;
                if (regionBounds[r] is { } rb)
                {
                    top = Math.Min(rb.Top, cursor + 6);
                    bottom = rb.Bottom;
                    rect.Union(new Rect(rb.Left, rb.Top, rb.Width, rb.Height));
                }
                else
                {
                    top = cursor;
                    bottom = cursor + 70;
                }
                bands.Add((top, bottom));
                cursor = Math.Max(cursor, bottom) + 8;
            }
            rect.Union(new Point(rect.X, bands[^1].Bottom + 6));
            if (rect.Top > s.Y) rect.Union(new Point(s.X, s.Y));

            if (regionCount > 1)
            {
                separators = new List<double>();
                for (int r = 1; r < regionCount; r++)
                {
                    double prevBottom = bands[r - 1].Bottom, nextTop = bands[r].Top;
                    separators.Add(nextTop > prevBottom ? (prevBottom + nextTop) / 2 : prevBottom + 4);
                }
                _regionSeparators[s.Id] = separators;
            }
        }

        if (s.Kind == StateKind.State)
        {
            visual.Width = rect.Width;
            visual.Height = rect.Height;
        }

        SetLeft(visual, rect.X);
        SetTop(visual, rect.Y);
        SetZIndex(visual, 10 + depth * 2);
        Children.Add(visual);
        _bounds[s.Id] = rect;

        // Szaggatott régióelválasztók (a doboz fölött, a gyerekek alatt)
        if (separators != null)
        {
            foreach (var y in separators)
            {
                AddShape(new Shapes.Line
                {
                    X1 = rect.Left + 1, X2 = rect.Right - 1, Y1 = y, Y2 = y,
                    Stroke = StateStroke,
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection { 6, 4 },
                    IsHitTestVisible = false
                }, 11 + depth * 2);
            }
        }
        return rect;
    }

    /// <summary>Az összetett állapot melyik régiójába esik a megadott y koordináta.</summary>
    private int RegionAt(UmlState composite, double y)
    {
        if (!_regionSeparators.TryGetValue(composite.Id, out var separators)) return 0;
        return separators.Count(sep => y > sep);
    }

    private FrameworkElement BuildStateVisual(UmlState s, bool composite)
    {
        bool selected = ReferenceEquals(Selected, s);
        bool isSource = ReferenceEquals(_transitionSource, s);
        var highlight = selected ? SelectionBrush : isSource ? SourceBrush : null;
        double thickness = highlight != null ? 2.5 : 1.2;
        var cursor = _mode == StateEditorMode.Select ? Cursors.SizeAll : Cursors.Hand;

        switch (s.Kind)
        {
            case StateKind.Initial:
                return new Shapes.Ellipse
                {
                    Width = 22, Height = 22,
                    Fill = Brushes.Black,
                    Stroke = highlight,
                    StrokeThickness = thickness,
                    Tag = s, Cursor = cursor,
                    ToolTip = $"{s.Name} (kezdőállapot)"
                };

            case StateKind.Final:
            {
                var grid = new Grid { Width = 26, Height = 26, Tag = s, Cursor = cursor, ToolTip = $"{s.Name} (végállapot)" };
                grid.Children.Add(new Shapes.Ellipse { Stroke = highlight ?? Brushes.Black, StrokeThickness = thickness + 0.3, Fill = Brushes.White });
                grid.Children.Add(new Shapes.Ellipse { Width = 15, Height = 15, Fill = Brushes.Black });
                return grid;
            }

            case StateKind.ShallowHistory:
            case StateKind.DeepHistory:
            {
                var grid = new Grid { Width = 28, Height = 28, Tag = s, Cursor = cursor, ToolTip = $"{s.Name} ({UmlFormat.KindName(s.Kind).ToLowerInvariant()})" };
                grid.Children.Add(new Shapes.Ellipse { Stroke = highlight ?? Brushes.Black, StrokeThickness = thickness, Fill = Brushes.White });
                grid.Children.Add(new TextBlock
                {
                    Text = s.Kind == StateKind.DeepHistory ? "H*" : "H",
                    FontWeight = FontWeights.Bold,
                    FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontFamily = new FontFamily("Segoe UI")
                });
                return grid;
            }

            case StateKind.Fork:
            case StateKind.Join:
                return new Shapes.Rectangle
                {
                    Width = s.IsVertical ? 7 : 90,
                    Height = s.IsVertical ? 90 : 7,
                    Fill = highlight ?? Brushes.Black,
                    Tag = s, Cursor = cursor,
                    ToolTip = $"{s.Name} ({UmlFormat.KindName(s.Kind).ToLowerInvariant()})"
                };

            case StateKind.EntryPoint:
            case StateKind.ExitPoint:
            {
                var grid = new Grid { Width = 18, Height = 18, Tag = s, Cursor = cursor, ToolTip = $"{s.Name} ({UmlFormat.KindName(s.Kind).ToLowerInvariant()})" };
                var stroke = highlight ?? Brushes.Black;
                grid.Children.Add(new Shapes.Ellipse { Stroke = stroke, StrokeThickness = thickness, Fill = Brushes.White });
                if (s.Kind == StateKind.ExitPoint)
                {
                    grid.Children.Add(new Shapes.Line { X1 = 5, Y1 = 5, X2 = 13, Y2 = 13, Stroke = stroke, StrokeThickness = thickness });
                    grid.Children.Add(new Shapes.Line { X1 = 13, Y1 = 5, X2 = 5, Y2 = 13, Stroke = stroke, StrokeThickness = thickness });
                }
                return grid;
            }

            case StateKind.Choice:
                return new Shapes.Polygon
                {
                    Points = new PointCollection { new Point(16, 0), new Point(32, 16), new Point(16, 32), new Point(0, 16) },
                    Width = 32, Height = 32,
                    Fill = Brushes.White,
                    Stroke = highlight ?? Brushes.Black,
                    StrokeThickness = thickness,
                    Tag = s, Cursor = cursor,
                    ToolTip = $"{s.Name} (döntési pont)"
                };

            default:
            {
                var panel = new StackPanel
                {
                    VerticalAlignment = composite ? VerticalAlignment.Top : VerticalAlignment.Center
                };
                panel.Children.Add(MakeText(string.IsNullOrWhiteSpace(s.Name) ? "(névtelen)" : s.Name, 13,
                    FontWeights.Bold, HorizontalAlignment.Center, new Thickness(12, 6, 12, 6)));

                var actions = new List<string>();
                if (!string.IsNullOrWhiteSpace(s.EntryAction)) actions.Add($"entry / {s.EntryAction.Trim()}");
                if (!string.IsNullOrWhiteSpace(s.DoActivity)) actions.Add($"do / {s.DoActivity.Trim()}");
                if (!string.IsNullOrWhiteSpace(s.ExitAction)) actions.Add($"exit / {s.ExitAction.Trim()}");
                if (actions.Count > 0)
                {
                    var list = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
                    foreach (var a in actions)
                        list.Children.Add(MakeText(a, 11, FontWeights.Normal,
                            composite ? HorizontalAlignment.Center : HorizontalAlignment.Left, new Thickness(10, 1, 10, 1)));
                    panel.Children.Add(new Border
                    {
                        BorderBrush = composite ? Brushes.Black : Brushes.Gray,
                        BorderThickness = new Thickness(0, 1, 0, composite ? 1 : 0),
                        Padding = new Thickness(0, 3, 0, 0),
                        Child = list
                    });
                }

                return new Border
                {
                    Child = panel,
                    Tag = s,
                    MinWidth = composite ? 160 : 100,
                    MinHeight = 38,
                    CornerRadius = new CornerRadius(composite ? 14 : 10),
                    Background = composite ? CompositeFill : StateFill,
                    BorderBrush = highlight ?? StateStroke,
                    BorderThickness = new Thickness(thickness),
                    Cursor = cursor,
                    SnapsToDevicePixels = true
                };
            }
        }
    }

    private static TextBlock MakeText(string text, double size, FontWeight weight, HorizontalAlignment align, Thickness margin) =>
        new()
        {
            Text = text,
            FontSize = size,
            FontWeight = weight,
            HorizontalAlignment = align,
            Margin = margin,
            FontFamily = new FontFamily("Segoe UI")
        };

    private static string PairKey(UmlTransition t) =>
        string.CompareOrdinal(t.SourceId, t.TargetId) < 0 ? t.SourceId + "|" + t.TargetId : t.TargetId + "|" + t.SourceId;

    private static bool IsPseudo(UmlState s) => s.Kind != StateKind.State;

    private void DrawTransition(UmlTransition t, double offset)
    {
        var source = Machine.FindState(t.SourceId);
        var target = Machine.FindState(t.TargetId);
        if (source == null || target == null ||
            !_bounds.TryGetValue(source.Id, out var a) || !_bounds.TryGetValue(target.Id, out var b)) return;

        // A kanonikus irány (azonosítók szerint) biztosítja, hogy az oda-vissza átmenetek külön oldalra kerüljenek.
        if (string.CompareOrdinal(t.SourceId, t.TargetId) > 0) offset = -offset;

        bool nested = Machine.IsAncestor(source, target) || Machine.IsAncestor(target, source);
        List<Point> points;
        if (nested)
            points = NestedRoute(source, a, target, b);
        else if (Machine.OrthogonalTransitions)
            points = OrthogonalRoute(source, a, target, b, offset);
        else
            points = StraightRoute(source, a, target, b, offset);

        DrawPath(t, points);
    }

    /// <summary>Egyenes vonal a két alakzat széle között (párhuzamos átmeneteknél eltolva).</summary>
    private static List<Point> StraightRoute(UmlState source, Rect a, UmlState target, Rect b, double offset)
    {
        var ca = Center(a);
        var cb = Center(b);
        var dir = cb - ca;
        if (dir.Length < 0.001) dir = new Vector(1, 0);
        dir.Normalize();
        var normal = new Vector(-dir.Y, dir.X);
        var shiftedA = ca + normal * offset;
        var shiftedB = cb + normal * offset;
        return new List<Point> { BoundaryPoint(source, a, shiftedA, shiftedB), BoundaryPoint(target, b, shiftedB, shiftedA) };
    }

    /// <summary>
    /// Derékszögű útvonal: ha a két doboz egymás alatt/mellett van, egyetlen egyenes szakasz;
    /// különben Z alakú, három szakaszból álló vonal. (Akadályokat nem kerül ki.)
    /// </summary>
    private static List<Point> OrthogonalRoute(UmlState source, Rect a, UmlState target, Rect b, double offset)
    {
        bool aSmall = IsPseudo(source), bSmall = IsPseudo(target);
        var ca = Center(a);
        var cb = Center(b);

        // Egymás alatt: függőleges szakasz a közös vízszintes sávban
        double ovLeft = Math.Max(a.Left, b.Left), ovRight = Math.Min(a.Right, b.Right);
        if (ovRight - ovLeft > 6 && (b.Top >= a.Bottom || a.Top >= b.Bottom))
        {
            double x = aSmall ? ca.X : bSmall ? cb.X : (ovLeft + ovRight) / 2 + offset;
            if (x >= ovLeft && x <= ovRight)
                return b.Top >= a.Bottom
                    ? new List<Point> { new Point(x, a.Bottom), new Point(x, b.Top) }
                    : new List<Point> { new Point(x, a.Top), new Point(x, b.Bottom) };
        }

        // Egymás mellett: vízszintes szakasz a közös függőleges sávban
        double ovTop = Math.Max(a.Top, b.Top), ovBottom = Math.Min(a.Bottom, b.Bottom);
        if (ovBottom - ovTop > 6 && (b.Left >= a.Right || a.Left >= b.Right))
        {
            double y = aSmall ? ca.Y : bSmall ? cb.Y : (ovTop + ovBottom) / 2 + offset;
            if (y >= ovTop && y <= ovBottom)
                return b.Left >= a.Right
                    ? new List<Point> { new Point(a.Right, y), new Point(b.Left, y) }
                    : new List<Point> { new Point(a.Left, y), new Point(b.Right, y) };
        }

        double ClampOffset(Rect r, bool small, bool horizontal)
        {
            if (small) return 0;
            double half = Math.Max(0, (horizontal ? r.Height : r.Width) / 2 - 6);
            return Math.Clamp(offset, -half, half);
        }

        // Z alak
        if (Math.Abs(cb.X - ca.X) >= Math.Abs(cb.Y - ca.Y))
        {
            bool right = cb.X > ca.X;
            double y1 = ca.Y + ClampOffset(a, aSmall, true);
            double y2 = cb.Y + ClampOffset(b, bSmall, true);
            double x1 = right ? a.Right : a.Left;
            double x2 = right ? b.Left : b.Right;
            double mx = (x1 + x2) / 2 + offset;
            return new List<Point> { new Point(x1, y1), new Point(mx, y1), new Point(mx, y2), new Point(x2, y2) };
        }
        else
        {
            bool down = cb.Y > ca.Y;
            double x1 = ca.X + ClampOffset(a, aSmall, false);
            double x2 = cb.X + ClampOffset(b, bSmall, false);
            double y1 = down ? a.Bottom : a.Top;
            double y2 = down ? b.Top : b.Bottom;
            double my = (y1 + y2) / 2 + offset;
            return new List<Point> { new Point(x1, y1), new Point(x1, my), new Point(x2, my), new Point(x2, y2) };
        }
    }

    /// <summary>Átmenet egy állapot és a saját (közvetett) szülője között: a szülő legközelebbi széléig.</summary>
    private static List<Point> NestedRoute(UmlState source, Rect a, UmlState target, Rect b)
    {
        bool targetIsContainer = b.Contains(Center(a));
        var inner = targetIsContainer ? a : b;
        var outer = targetIsContainer ? b : a;
        var innerState = targetIsContainer ? source : target;
        var c = Center(inner);

        double dl = c.X - outer.Left, dr = outer.Right - c.X, dt = c.Y - outer.Top, db = outer.Bottom - c.Y;
        double min = Math.Min(Math.Min(dl, dr), Math.Min(dt, db));
        var edge = min == dl ? new Point(outer.Left, c.Y)
                 : min == dr ? new Point(outer.Right, c.Y)
                 : min == dt ? new Point(c.X, outer.Top)
                 : new Point(c.X, outer.Bottom);
        var start = BoundaryPoint(innerState, inner, c, edge);
        return targetIsContainer ? new List<Point> { start, edge } : new List<Point> { edge, start };
    }

    /// <summary>Az útvonal kirajzolása nyílheggyel, felirattal és kattintható sávval.</summary>
    private void DrawPath(UmlTransition t, List<Point> points)
    {
        if (points.Count < 2) return;
        bool selected = ReferenceEquals(Selected, t);
        var stroke = selected ? SelectionBrush : Brushes.Black;
        double thickness = selected ? 2 : 1.2;
        int z = TransitionZIndex + (selected ? 5 : 0);

        AddShape(new Shapes.Polyline { Points = new PointCollection(points), Stroke = stroke, StrokeThickness = thickness, Tag = t }, z);

        var tip = points[^1];
        var u = tip - points[^2];
        if (u.Length < 0.001) u = new Vector(1, 0);
        u.Normalize();
        AddArrowHead(t, tip, u, new Vector(-u.Y, u.X), stroke, thickness, z);

        var label = UmlFormat.TransitionLabel(t);
        if (label.Length > 0)
        {
            // A felirat a leghosszabb szakasz mellé kerül.
            int best = 0;
            double bestLength = -1;
            for (int i = 0; i < points.Count - 1; i++)
            {
                double len = (points[i + 1] - points[i]).Length;
                if (len > bestLength) { bestLength = len; best = i; }
            }
            var p1 = points[best];
            var p2 = points[best + 1];
            var mid = new Point((p1.X + p2.X) / 2, (p1.Y + p2.Y) / 2);
            if (Math.Abs(p1.X - p2.X) < 0.5)
                AddLabel(t, label, new Point(mid.X + 6, mid.Y), z, LabelAnchor.Left);
            else if (Math.Abs(p1.Y - p2.Y) < 0.5)
                AddLabel(t, label, new Point(mid.X, mid.Y - 10), z, LabelAnchor.Center);
            else
            {
                var d = p2 - p1;
                d.Normalize();
                AddLabel(t, label, mid + new Vector(-d.Y, d.X) * 12, z, LabelAnchor.Center);
            }
        }

        AddShape(new Shapes.Polyline
        {
            Points = new PointCollection(points),
            Stroke = Brushes.Transparent,
            StrokeThickness = 10,
            Tag = t,
            Cursor = Cursors.Hand
        }, z);
    }

    private void DrawSelfTransition(UmlTransition t, int index)
    {
        if (!_bounds.TryGetValue(t.SourceId, out var r)) return;

        double size = 30 + index * 18;
        if (Machine.OrthogonalTransitions)
        {
            // Derékszögű hurok a jobb felső sarokban
            double x1 = r.Right - Math.Min(24 + index * 10, r.Width / 2);
            double y2 = r.Top + Math.Min(14 + index * 8, r.Height / 2);
            DrawPath(t, new List<Point>
            {
                new Point(x1, r.Top), new Point(x1, r.Top - size), new Point(r.Right + size, r.Top - size),
                new Point(r.Right + size, y2), new Point(r.Right, y2)
            });
            return;
        }

        bool selected = ReferenceEquals(Selected, t);
        var stroke = selected ? SelectionBrush : Brushes.Black;
        double thickness = selected ? 2 : 1.2;
        int z = TransitionZIndex + (selected ? 5 : 0);

        var start = new Point(r.Left + r.Width * 0.7, r.Top);
        var end = new Point(r.Right, r.Top + Math.Min(18, r.Height / 2));
        var c1 = new Point(start.X, r.Top - size - 10);
        var c2 = new Point(r.Right + size + 10, end.Y);

        PathGeometry Loop() => new(new[]
        {
            new PathFigure(start, new PathSegment[] { new BezierSegment(c1, c2, end, true) }, false)
        });

        AddShape(new Shapes.Path { Data = Loop(), Stroke = stroke, StrokeThickness = thickness, Tag = t }, z);
        var u = end - c2;
        u.Normalize();
        AddArrowHead(t, end, u, new Vector(-u.Y, u.X), stroke, thickness, z);

        var label = UmlFormat.TransitionLabel(t);
        if (label.Length > 0)
            AddLabel(t, label, new Point(r.Right + size * 0.45, r.Top - size * 0.6 - 6), z, LabelAnchor.Center);

        AddShape(new Shapes.Path { Data = Loop(), Stroke = Brushes.Transparent, StrokeThickness = 10, Tag = t, Cursor = Cursors.Hand }, z);
    }

    private void AddArrowHead(UmlTransition t, Point tip, Vector u, Vector n, Brush stroke, double thickness, int z)
    {
        AddShape(new Shapes.Polyline
        {
            Points = new PointCollection { tip - u * 11 + n * 5, tip, tip - u * 11 - n * 5 },
            Stroke = stroke,
            StrokeThickness = thickness,
            Tag = t
        }, z);
    }

    private void AddShape(UIElement shape, int z)
    {
        SetZIndex(shape, z);
        Children.Add(shape);
    }

    private void AddLabel(UmlTransition t, string text, Point anchor, int z, LabelAnchor align)
    {
        var tb = MakeText(text, 11, FontWeights.Normal, HorizontalAlignment.Left, new Thickness(0));
        tb.Background = LabelBackground;
        tb.Padding = new Thickness(2, 0, 2, 0);
        tb.Tag = t;
        tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SetLeft(tb, align == LabelAnchor.Left ? anchor.X : anchor.X - tb.DesiredSize.Width / 2);
        SetTop(tb, anchor.Y - tb.DesiredSize.Height / 2);
        AddShape(tb, z + 1);
    }

    private static Point Center(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    /// <summary>Az átmenet végpontja az állapot alakzatának szélén.</summary>
    private static Point BoundaryPoint(UmlState state, Rect r, Point origin, Point toward)
    {
        var c = Center(r);
        switch (state.Kind)
        {
            case StateKind.Initial:
            case StateKind.Final:
            case StateKind.ShallowHistory:
            case StateKind.DeepHistory:
            case StateKind.EntryPoint:
            case StateKind.ExitPoint:
            {
                var v = toward - c;
                if (v.Length < 0.001) return c;
                v.Normalize();
                return c + v * (r.Width / 2);
            }
            case StateKind.Choice:
            {
                double dx = toward.X - c.X, dy = toward.Y - c.Y;
                double k = Math.Abs(dx) / (r.Width / 2) + Math.Abs(dy) / (r.Height / 2);
                return k < 0.001 ? c : new Point(c.X + dx / k, c.Y + dy / k);
            }
            default:
            {
                var o = r.Contains(origin) ? origin : c;
                double dx = toward.X - o.X, dy = toward.Y - o.Y;
                double tx = dx > 0 ? (r.Right - o.X) / dx : dx < 0 ? (r.Left - o.X) / dx : double.MaxValue;
                double ty = dy > 0 ? (r.Bottom - o.Y) / dy : dy < 0 ? (r.Top - o.Y) / dy : double.MaxValue;
                double tt = Math.Min(tx, ty);
                return tt is > 0 and < double.MaxValue ? new Point(o.X + dx * tt, o.Y + dy * tt) : c;
            }
        }
    }

    // ------------------------------------------------------------- egér és billentyűzet

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();

        var p = e.GetPosition(this);
        var hit = FindModelElement(e.OriginalSource as DependencyObject);

        switch (_mode)
        {
            case StateEditorMode.AddState:
                if (hit is not UmlTransition) CreateStateAt(p);
                break;

            case StateEditorMode.AddTransition:
                if (hit is UmlState clicked) HandleTransitionClick(clicked);
                else
                {
                    _transitionSource = null;
                    Redraw();
                    StatusMessage?.Invoke("Kattints a FORRÁS állapotra. (Esc: mégse)");
                }
                break;

            default:
                switch (hit)
                {
                    case ResizeHandle handle:
                        _resizing = handle.State;
                        CaptureMouse();
                        break;
                    case UmlState doubleClicked when e.ClickCount == 2:
                        StateDoubleClicked?.Invoke(this, doubleClicked);
                        break;
                    case UmlState state:
                        Select(state);
                        BeginDrag(state, p);
                        break;
                    default:
                        Select(hit);
                        break;
                }
                break;
        }
        e.Handled = true;
    }

    private void BeginDrag(UmlState s, Point p)
    {
        _dragging = s;
        _dragStart = p;
        var subtree = Machine.Descendants(s).Append(s).ToList();
        _dragOrigins = subtree.ToDictionary(x => x.Id, x => new Point(x.X, x.Y));
        _dragSubtree = subtree.Select(x => x.Id).ToHashSet();
        CaptureMouse();
    }

    /// <summary>A pontot tartalmazó legbelső normál állapot (ebbe kerül az új vagy áthúzott elem).</summary>
    private UmlState? InnermostContainer(Point p, ICollection<string>? exclude = null, double tolerance = 0)
    {
        UmlState? best = null;
        double bestArea = double.MaxValue;
        foreach (var s in Machine.States)
        {
            if (s.Kind != StateKind.State || (exclude != null && exclude.Contains(s.Id))) continue;
            if (!_bounds.TryGetValue(s.Id, out var r)) continue;
            if (tolerance > 0) r.Inflate(tolerance, tolerance);
            if (!r.Contains(p)) continue;
            double area = r.Width * r.Height;
            if (area < bestArea)
            {
                bestArea = area;
                best = s;
            }
        }
        return best;
    }

    private void CreateStateAt(Point p)
    {
        bool history = _newStateKind is StateKind.ShallowHistory or StateKind.DeepHistory;
        bool connectionPoint = _newStateKind is StateKind.EntryPoint or StateKind.ExitPoint;

        // A belépési/kilépési pontot az összetett állapot szélére is lehet tenni (kis ráhagyással).
        var container = InnermostContainer(p, null, connectionPoint ? 14 : 0);
        if ((history || connectionPoint) && container == null)
        {
            StatusMessage?.Invoke($"{UmlFormat.KindName(_newStateKind)} csak összetett állapotba tehető: kattints egy állapot belsejébe vagy szélére.");
            return;
        }

        int region = container != null && !connectionPoint ? RegionAt(container, p.Y) : 0;
        var siblings = container == null ? Machine.ChildrenOf(null) : Machine.ChildrenOf(container, region);
        if (_newStateKind == StateKind.Initial && siblings.Any(x => x.Kind == StateKind.Initial))
        {
            StatusMessage?.Invoke("Ebben a régióban már van kezdőállapot.");
            FinishCreation();
            Redraw();
            return;
        }
        if (history && container != null && Machine.ChildrenOf(container).Any(x => x.Kind == _newStateKind))
        {
            StatusMessage?.Invoke($"Ebben az összetett állapotban már van {UmlFormat.KindName(_newStateKind).ToLowerInvariant()}.");
            FinishCreation();
            Redraw();
            return;
        }

        var baseName = _newStateKind switch
        {
            StateKind.Initial => "Kezdo",
            StateKind.Final => "Vege",
            StateKind.Choice => "Dontes",
            StateKind.ShallowHistory => "Elozmeny",
            StateKind.DeepHistory => "MelyElozmeny",
            StateKind.Fork => "Fork",
            StateKind.Join => "Join",
            StateKind.EntryPoint => "Belepes",
            StateKind.ExitPoint => "Kilepes",
            _ => "Allapot"
        };
        var state = new UmlState
        {
            Name = Machine.CreateUniqueStateName(baseName),
            Kind = _newStateKind,
            ParentId = container?.Id ?? "",
            RegionIndex = region,
            X = Snap(p.X - (connectionPoint ? 9 : 0)),
            Y = Snap(p.Y - (connectionPoint ? 9 : 0))
        };
        Machine.States.Add(state);
        FinishCreation();
        Select(state);
        var regionText = container != null && container.RegionCount > 1 ? $" ({region + 1}. régió)" : "";
        StatusMessage?.Invoke(container == null
            ? $"„{state.Name}” létrehozva."
            : $"„{state.Name}” létrehozva a(z) „{container.Name}” állapotban{regionText}.");
    }

    private void HandleTransitionClick(UmlState clicked)
    {
        if (_transitionSource == null)
        {
            if (clicked.Kind == StateKind.Final)
            {
                StatusMessage?.Invoke("Végállapotból nem indulhat átmenet. Válassz másik forrást.");
                return;
            }
            _transitionSource = clicked;
            Redraw();
            StatusMessage?.Invoke($"Forrás: {clicked.Name}. Most kattints a CÉL állapotra (ugyanarra is lehet).");
            return;
        }

        var source = _transitionSource;
        if (clicked.Kind == StateKind.Initial)
        {
            StatusMessage?.Invoke("Kezdőállapotba nem vezethet átmenet. Válassz másik célt.");
            return;
        }
        if (ReferenceEquals(source, clicked) && source.Kind != StateKind.State)
        {
            StatusMessage?.Invoke("Önmagába visszatérő átmenet csak normál állapotnál megengedett.");
            return;
        }

        var transition = new UmlTransition { SourceId = source.Id, TargetId = clicked.Id };
        Machine.Transitions.Add(transition);
        FinishCreation();
        Select(transition);
        StatusMessage?.Invoke($"Átmenet létrehozva: {source.Name} → {clicked.Name}. Add meg az eseményt a jobb oldalon.");
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);

        if (_resizing != null && e.LeftButton == MouseButtonState.Pressed)
        {
            double w = Math.Max(60, Snap(p.X - _resizing.X));
            double h = Math.Max(36, Snap(p.Y - _resizing.Y));
            if (w != _resizing.Width) _resizing.Width = w;
            if (h != _resizing.Height) _resizing.Height = h;
            return;
        }

        if (_dragging != null && e.LeftButton == MouseButtonState.Pressed)
        {
            // Az egész részfa együtt mozog; a bal/felső szélen túl nem tolható.
            double dx = Snap(p.X - _dragStart.X);
            double dy = Snap(p.Y - _dragStart.Y);
            dx = Math.Max(dx, -_dragOrigins.Values.Min(o => o.X));
            dy = Math.Max(dy, -_dragOrigins.Values.Min(o => o.Y));
            foreach (var (id, origin) in _dragOrigins)
            {
                var s = Machine.FindState(id);
                if (s == null) continue;
                if (s.X != origin.X + dx) s.X = origin.X + dx;
                if (s.Y != origin.Y + dy) s.Y = origin.Y + dy;
            }
            return;
        }

        if (_mode == StateEditorMode.AddTransition && _transitionSource != null &&
            _bounds.TryGetValue(_transitionSource.Id, out var srcRect))
        {
            if (_rubberBand == null)
            {
                _rubberBand = new Shapes.Line
                {
                    Stroke = SourceBrush,
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                AddShape(_rubberBand, 400);
            }
            var start = Center(srcRect);
            _rubberBand.X1 = start.X;
            _rubberBand.Y1 = start.Y;
            _rubberBand.X2 = p.X;
            _rubberBand.Y2 = p.Y;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);

        if (_resizing != null)
        {
            _resizing = null;
            ReleaseMouseCapture();
            return;
        }

        if (_dragging != null)
        {
            var state = _dragging;
            var subtree = _dragSubtree;
            _dragging = null;
            ReleaseMouseCapture(); // ez törli a húzási állapotot (OnLostMouseCapture)
            Reparent(state, subtree);
        }
    }

    /// <summary>Húzás után: abba az állapotba kerül az elem, amelyre ráejtettük (vagy a legfelső szintre).</summary>
    private void Reparent(UmlState state, HashSet<string> subtree)
    {
        // Friss befoglaló téglalapok úgy, hogy a húzott részfa ne nyújtsa a régi szülőt.
        _dragSubtree = subtree;
        Redraw();
        _dragSubtree = new HashSet<string>();

        if (_bounds.TryGetValue(state.Id, out var r))
        {
            bool connectionPoint = UmlStateMachine.IsConnectionPoint(state);
            var container = InnermostContainer(Center(r), subtree, connectionPoint ? 14 : 0);
            var newParentId = container?.Id ?? "";
            int newRegion = container != null && !connectionPoint ? RegionAt(container, Center(r).Y) : 0;
            if (newParentId != (state.ParentId ?? ""))
            {
                state.ParentId = newParentId;
                state.RegionIndex = newRegion;
                StatusMessage?.Invoke(container == null
                    ? $"„{state.Name}” a legfelső szintre került."
                    : $"„{state.Name}” mostantól a(z) „{container.Name}” alállapota" +
                      (container.RegionCount > 1 ? $" ({newRegion + 1}. régió)." : "."));
            }
            else if (container != null && container.RegionCount > 1 && newRegion != Machine.RegionOf(state))
            {
                state.RegionIndex = newRegion;
                StatusMessage?.Invoke($"„{state.Name}” átkerült a(z) „{container.Name}” {newRegion + 1}. régiójába.");
            }
        }
        Redraw();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragging = null;
        _resizing = null;
        _dragSubtree = new HashSet<string>();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Delete)
        {
            DeleteSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CancelMode();
            e.Handled = true;
        }
    }

    private object? FindModelElement(DependencyObject? d)
    {
        while (d != null && !ReferenceEquals(d, this))
        {
            if (d is FrameworkElement { Tag: UmlState or UmlTransition or ResizeHandle } fe)
                return fe.Tag;
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private static double Snap(double v) => Math.Round(v / GridSize) * GridSize;

    // ------------------------------------------------------------- export

    public void ExportPng(string path)
    {
        var previousSelection = Selected;
        Selected = null;
        Background = Brushes.White;
        Redraw();
        UpdateLayout();
        try
        {
            // A hurkok és feliratok a dobozokon kívül is lehetnek, ezért ráhagyással számolunk.
            double w = Math.Max(100, _bounds.Values.Select(b => b.Right).DefaultIfEmpty(0).Max() + 120);
            double h = Math.Max(100, _bounds.Values.Select(b => b.Bottom).DefaultIfEmpty(0).Max() + 60);

            var visual = new DrawingVisual();
            using (var ctx = visual.RenderOpen())
            {
                var brush = new VisualBrush(this)
                {
                    Stretch = Stretch.Fill,
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = new Rect(0, 0, w, h)
                };
                ctx.DrawRectangle(brush, null, new Rect(0, 0, w, h));
            }
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(w), (int)Math.Ceiling(h), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(path);
            encoder.Save(stream);
        }
        finally
        {
            Background = DiagramCanvas.GridBrush;
            Selected = previousSelection;
            Redraw();
        }
    }

    private static Brush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }
}
