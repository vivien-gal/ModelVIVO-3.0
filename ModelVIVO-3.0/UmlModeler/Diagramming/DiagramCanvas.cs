using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UmlModeler.Core;
using Shapes = System.Windows.Shapes;

namespace UmlModeler.Diagramming;

public enum EditorMode { Select, AddClass, AddRelationship }

/// <summary>
/// Az osztálydiagram rajzfelülete. A modellből minden változáskor újrarajzolja
/// a teljes diagramot (egyszerű és hibatűrő megoldás kis–közepes modellekhez).
/// Kezeli a kijelölést, a húzást, valamint új osztályok és kapcsolatok létrehozását.
/// </summary>
public class DiagramCanvas : Canvas, IDiagramEditor
{
    private const double GridSize = 10;
    private const int ClassZIndex = 10;

    private static readonly Brush SelectionBrush = Freeze(new SolidColorBrush(Color.FromRgb(0, 120, 215)));
    private static readonly Brush SourceBrush = Brushes.OrangeRed;
    private static readonly Brush ClassFill = Freeze(new SolidColorBrush(Color.FromRgb(255, 251, 222)));
    private static readonly Brush AbstractFill = Freeze(new SolidColorBrush(Color.FromRgb(255, 240, 214)));
    private static readonly Brush InterfaceFill = Freeze(new SolidColorBrush(Color.FromRgb(226, 245, 226)));
    private static readonly Brush EnumFill = Freeze(new SolidColorBrush(Color.FromRgb(232, 232, 250)));
    private static readonly Brush LabelBackground = Freeze(new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)));
    internal static readonly Brush GridBrush = CreateGridBrush();

    private readonly Dictionary<string, Rect> _bounds = new();
    private UmlModel? _model;
    private UmlClass? _dragging;
    private Vector _dragOffset;
    private UmlClass? _relationSource;
    private Shapes.Line? _rubberBand;
    private ClassKind _newClassKind;
    private RelationshipKind _newRelationshipKind;
    private bool _newBidirectional;

    public DiagramCanvas()
    {
        Background = GridBrush;
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Width = 1600;
        Height = 1000;
    }

    public EditorMode Mode { get; private set; } = EditorMode.Select;

    /// <summary>Éppen új elem vagy kapcsolat létrehozása folyik-e.</summary>
    public bool IsCreating => Mode != EditorMode.Select;

    /// <summary>A kijelölt elem: <see cref="UmlClass"/>, <see cref="UmlRelationship"/> vagy null.</summary>
    public object? Selected { get; private set; }

    public event EventHandler? SelectionChanged;

    /// <summary>Egy létrehozás befejeződött, a vászon visszaállt kijelölő módba.</summary>
    public event EventHandler? ModeReset;

    /// <summary>Dupla kattintás egy osztályon (pl. átnevezéshez).</summary>
    public event EventHandler<UmlClass>? ClassDoubleClicked;

    public event Action<string>? StatusMessage;

    public UmlModel? Model
    {
        get => _model;
        set
        {
            _model = value;
            Selected = null;
            _relationSource = null;
            _dragging = null;
            Redraw();
        }
    }

    // ------------------------------------------------------------------ módok

    public void StartAddClass(ClassKind kind)
    {
        Mode = EditorMode.AddClass;
        _newClassKind = kind;
        _relationSource = null;
        Cursor = Cursors.Cross;
        StatusMessage?.Invoke($"Új {UmlFormat.KindName(kind).ToLowerInvariant()}: kattints a diagram egy üres pontjára. (Esc: mégse)");
        Redraw();
    }

    public void StartAddRelationship(RelationshipKind kind, bool bidirectional = false)
    {
        Mode = EditorMode.AddRelationship;
        _newRelationshipKind = kind;
        _newBidirectional = bidirectional;
        _relationSource = null;
        Cursor = Cursors.Cross;
        StatusMessage?.Invoke($"{UmlFormat.KindName(kind)} ({UmlFormat.DirectionHint(kind)}): kattints a FORRÁS osztályra. (Esc: mégse)");
        Redraw();
    }

    public void SetSelectMode()
    {
        if (Mode == EditorMode.Select && _relationSource == null) return;
        Mode = EditorMode.Select;
        _relationSource = null;
        Cursor = null;
        Redraw();
    }

    public void CancelMode()
    {
        bool wasCreating = Mode != EditorMode.Select;
        FinishCreation();
        Redraw();
        if (wasCreating) StatusMessage?.Invoke("Létrehozás megszakítva.");
    }

    private void FinishCreation()
    {
        Mode = EditorMode.Select;
        _relationSource = null;
        Cursor = null;
        ModeReset?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------- kijelölés

    public void Select(object? item)
    {
        Selected = item;
        Redraw();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        if (item is UmlClass c && _bounds.TryGetValue(c.Id, out var rect))
            BringIntoView(rect);
    }

    public void DeleteSelected()
    {
        if (_model == null) return;
        switch (Selected)
        {
            case UmlClass c:
                _model.RemoveClass(c);
                StatusMessage?.Invoke($"„{c.Name}” törölve.");
                break;
            case UmlRelationship r:
                _model.Relationships.Remove(r);
                StatusMessage?.Invoke("Kapcsolat törölve.");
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
        _rubberBand = null;
        if (_model == null) return;

        // 1. Osztályok – előbb ezek kellenek, mert a méretük alapján húzzuk a vonalakat.
        foreach (var c in _model.Classes)
        {
            var visual = BuildClassVisual(c);
            SetLeft(visual, c.X);
            SetTop(visual, c.Y);
            SetZIndex(visual, ClassZIndex);
            Children.Add(visual);
            visual.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _bounds[c.Id] = new Rect(c.X, c.Y, visual.DesiredSize.Width, visual.DesiredSize.Height);
        }

        // 2. Kapcsolatok (az osztályok alatt). Az azonos osztálypár közötti kapcsolatokat
        //    széthúzzuk, hogy mind látható és kijelölhető legyen; az önmagába mutatók hurkok.
        foreach (var group in _model.Relationships.Where(r => r.SourceId != r.TargetId).GroupBy(PairKey))
        {
            var list = group.ToList();
            for (int i = 0; i < list.Count; i++)
                DrawRelationship(list[i], (i - (list.Count - 1) / 2.0) * 18);
        }
        foreach (var group in _model.Relationships.Where(r => r.SourceId == r.TargetId).GroupBy(r => r.SourceId))
        {
            int i = 0;
            foreach (var r in group) DrawSelfRelationship(r, i++);
        }

        // 3. A vászon mérete kövesse a tartalmat, hogy görgethető legyen.
        double right = _bounds.Values.Select(b => b.Right).DefaultIfEmpty(0).Max();
        double bottom = _bounds.Values.Select(b => b.Bottom).DefaultIfEmpty(0).Max();
        Width = Math.Max(1600, right + 400);
        Height = Math.Max(1000, bottom + 400);
    }

    private FrameworkElement BuildClassVisual(UmlClass c)
    {
        bool selected = ReferenceEquals(Selected, c);
        bool isSource = ReferenceEquals(_relationSource, c);

        var panel = new StackPanel();

        var header = new StackPanel { Margin = new Thickness(8, 4, 8, 4) };
        var stereotype = UmlFormat.Stereotype(c.Kind);
        if (stereotype != null)
            header.Children.Add(MakeText(stereotype, 11, FontStyles.Normal, FontWeights.Normal, HorizontalAlignment.Center));
        bool italic = c.Kind is ClassKind.AbstractClass or ClassKind.Interface;
        header.Children.Add(MakeText(string.IsNullOrWhiteSpace(c.Name) ? "(névtelen)" : c.Name, 13,
            italic ? FontStyles.Italic : FontStyles.Normal, FontWeights.Bold, HorizontalAlignment.Center));
        panel.Children.Add(header);

        panel.Children.Add(Compartment(c.Attributes.Select(a => (UmlFormat.Attribute(a, c.Kind), a.IsStatic, false))));
        if (c.Kind != ClassKind.Enumeration || c.Operations.Count > 0)
            panel.Children.Add(Compartment(c.Operations.Select(o => (UmlFormat.Operation(o), o.IsStatic, o.IsAbstract))));

        return new Border
        {
            Child = panel,
            Tag = c,
            MinWidth = 140,
            Background = c.Kind switch
            {
                ClassKind.Interface => InterfaceFill,
                ClassKind.Enumeration => EnumFill,
                ClassKind.AbstractClass => AbstractFill,
                _ => ClassFill
            },
            BorderBrush = selected ? SelectionBrush : isSource ? SourceBrush : Brushes.Black,
            BorderThickness = new Thickness(selected || isSource ? 2 : 1),
            Cursor = Mode == EditorMode.Select ? Cursors.SizeAll : Cursors.Hand,
            SnapsToDevicePixels = true
        };
    }

    private static FrameworkElement Compartment(IEnumerable<(string Text, bool Underline, bool Italic)> lines)
    {
        var sp = new StackPanel { MinHeight = 10 };
        foreach (var (text, underline, italic) in lines)
        {
            var tb = MakeText(text, 12, italic ? FontStyles.Italic : FontStyles.Normal, FontWeights.Normal, HorizontalAlignment.Left);
            tb.Margin = new Thickness(8, 1, 8, 1);
            if (underline) tb.TextDecorations = TextDecorations.Underline;
            sp.Children.Add(tb);
        }
        return new Border
        {
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 2, 0, 2),
            Child = sp
        };
    }

    private static TextBlock MakeText(string text, double size, FontStyle style, FontWeight weight, HorizontalAlignment align) =>
        new()
        {
            Text = text,
            FontSize = size,
            FontStyle = style,
            FontWeight = weight,
            HorizontalAlignment = align,
            FontFamily = new FontFamily("Segoe UI")
        };

    private static string PairKey(UmlRelationship r) =>
        string.CompareOrdinal(r.SourceId, r.TargetId) < 0 ? r.SourceId + "|" + r.TargetId : r.TargetId + "|" + r.SourceId;

    private void DrawRelationship(UmlRelationship r, double offset)
    {
        if (!_bounds.TryGetValue(r.SourceId, out var a) || !_bounds.TryGetValue(r.TargetId, out var b)) return;

        var ca = Center(a);
        var cb = Center(b);

        // A kanonikus (azonosítók szerinti) irány miatt az ellentétes irányú kapcsolatok is szétválnak.
        bool ordered = string.CompareOrdinal(r.SourceId, r.TargetId) < 0;
        var dir = ordered ? cb - ca : ca - cb;
        if (dir.Length < 0.001) dir = new Vector(1, 0);
        dir.Normalize();
        var normal = new Vector(-dir.Y, dir.X);

        var shiftedA = ca + normal * offset;
        var shiftedB = cb + normal * offset;
        var pa = RayExit(a, shiftedA, shiftedB);
        var pb = RayExit(b, shiftedB, shiftedA);
        DrawRelationshipPath(r, new List<Point> { pa, pb });
    }

    /// <summary>Önmagába mutató kapcsolat (pl. Szemely → Szemely „mentor”): hurok a jobb felső sarokban.</summary>
    private void DrawSelfRelationship(UmlRelationship r, int index)
    {
        if (!_bounds.TryGetValue(r.SourceId, out var b)) return;
        double size = 34 + index * 16;
        double x1 = b.Right - Math.Min(26 + index * 14, b.Width / 2);
        double y2 = b.Top + Math.Min(18 + index * 10, b.Height / 2);
        DrawRelationshipPath(r, new List<Point>
        {
            new Point(x1, b.Top), new Point(x1, b.Top - size), new Point(b.Right + size, b.Top - size),
            new Point(b.Right + size, y2), new Point(b.Right, y2)
        });
    }

    /// <summary>A kapcsolat vonala a végződésekkel (nyíl, háromszög, rombusz) és a feliratokkal.</summary>
    private void DrawRelationshipPath(UmlRelationship r, List<Point> points)
    {
        bool selected = ReferenceEquals(Selected, r);
        var stroke = selected ? SelectionBrush : Brushes.Black;
        double thickness = selected ? 2 : 1.2;
        int z = selected ? 5 : 0;

        var line = new Shapes.Polyline { Points = new PointCollection(points), Stroke = stroke, StrokeThickness = thickness, Tag = r };
        if (r.Kind is RelationshipKind.Realization or RelationshipKind.Dependency)
            line.StrokeDashArray = new DoubleCollection { 6, 3 };
        AddShape(line, z);

        var start = points[0];
        var end = points[^1];
        var uStart = Unit(points[1] - start);   // a vonal iránya a kezdőpontból kifelé
        var uEnd = Unit(end - points[^2]);      // a vonal iránya a végpontba befelé
        var nStart = new Vector(-uStart.Y, uStart.X);
        var nEnd = new Vector(-uEnd.Y, uEnd.X);

        switch (r.Kind)
        {
            case RelationshipKind.Generalization:
            case RelationshipKind.Realization:
            {
                var baseCenter = end - uEnd * 14;
                AddShape(Polygon(r, stroke, Brushes.White, end, baseCenter + nEnd * 8, baseCenter - nEnd * 8), z);
                break;
            }
            case RelationshipKind.Dependency:
                AddShape(OpenArrow(r, end, uEnd, stroke, thickness), z);
                break;
            case RelationshipKind.Association:
                AddShape(OpenArrow(r, end, uEnd, stroke, thickness), z);
                if (r.IsBidirectional) AddShape(OpenArrow(r, start, -uStart, stroke, thickness), z);
                break;
            case RelationshipKind.Aggregation:
            case RelationshipKind.Composition:
            {
                var fill = r.Kind == RelationshipKind.Composition ? stroke : Brushes.White;
                AddShape(Polygon(r, stroke, fill, start, start + uStart * 10 + nStart * 6, start + uStart * 20, start + uStart * 10 - nStart * 6), z);
                if (r.IsBidirectional) AddShape(OpenArrow(r, end, uEnd, stroke, thickness), z);
                break;
            }
        }

        // Feliratok: név a leghosszabb szakasz közepén, multiplicitások a végek mellett
        int best = 0;
        double bestLength = -1;
        for (int i = 0; i < points.Count - 1; i++)
        {
            double len = (points[i + 1] - points[i]).Length;
            if (len > bestLength) { bestLength = len; best = i; }
        }
        var segment = Unit(points[best + 1] - points[best]);
        var mid = new Point((points[best].X + points[best + 1].X) / 2, (points[best].Y + points[best + 1].Y) / 2);
        var name = r.Kind == RelationshipKind.Dependency && string.IsNullOrWhiteSpace(r.Name) ? "«use»" : r.Name;
        if (!string.IsNullOrWhiteSpace(name)) AddLabel(r, name, mid + new Vector(-segment.Y, segment.X) * 10, z, true);
        if (!string.IsNullOrWhiteSpace(r.SourceMultiplicity)) AddLabel(r, r.SourceMultiplicity, start + uStart * 28 - nStart * 12, z, false);
        if (!string.IsNullOrWhiteSpace(r.TargetMultiplicity)) AddLabel(r, r.TargetMultiplicity, end - uEnd * 28 - nEnd * 12, z, false);

        // Széles, átlátszó vonal a könnyebb kattintáshoz
        AddShape(new Shapes.Polyline
        {
            Points = new PointCollection(points),
            Stroke = Brushes.Transparent,
            StrokeThickness = 10,
            Tag = r,
            Cursor = Cursors.Hand
        }, z);
    }

    private static Shapes.Polyline OpenArrow(UmlRelationship r, Point tip, Vector u, Brush stroke, double thickness)
    {
        var n = new Vector(-u.Y, u.X);
        return new Shapes.Polyline
        {
            Points = new PointCollection { tip - u * 12 + n * 6, tip, tip - u * 12 - n * 6 },
            Stroke = stroke,
            StrokeThickness = thickness,
            Tag = r
        };
    }

    private static Vector Unit(Vector v)
    {
        if (v.Length < 0.001) return new Vector(1, 0);
        v.Normalize();
        return v;
    }

    /// <summary>A téglalapon belüli pontból a cél felé induló sugár kilépési pontja a téglalap szélén.</summary>
    private static Point RayExit(Rect r, Point origin, Point toward)
    {
        var o = r.Contains(origin) ? origin : Center(r);
        double dx = toward.X - o.X, dy = toward.Y - o.Y;
        double tx = dx > 0 ? (r.Right - o.X) / dx : dx < 0 ? (r.Left - o.X) / dx : double.MaxValue;
        double ty = dy > 0 ? (r.Bottom - o.Y) / dy : dy < 0 ? (r.Top - o.Y) / dy : double.MaxValue;
        double t = Math.Min(tx, ty);
        return t is > 0 and < double.MaxValue ? new Point(o.X + dx * t, o.Y + dy * t) : ClipToRect(r, toward);
    }

    private static Shapes.Polygon Polygon(UmlRelationship r, Brush stroke, Brush fill, params Point[] points) =>
        new()
        {
            Points = new PointCollection(points),
            Stroke = stroke,
            Fill = fill,
            StrokeThickness = 1.2,
            Tag = r
        };

    private void AddShape(UIElement shape, int z)
    {
        SetZIndex(shape, z);
        Children.Add(shape);
    }

    private void AddLabel(UmlRelationship r, string text, Point center, int z, bool italic)
    {
        var tb = MakeText(text, 11, italic ? FontStyles.Italic : FontStyles.Normal, FontWeights.Normal, HorizontalAlignment.Left);
        tb.Background = LabelBackground;
        tb.Tag = r;
        tb.Padding = new Thickness(2, 0, 2, 0);
        tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SetLeft(tb, center.X - tb.DesiredSize.Width / 2);
        SetTop(tb, center.Y - tb.DesiredSize.Height / 2);
        AddShape(tb, z + 1);
    }

    private static Point Center(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    /// <summary>A téglalap középpontjából a megadott pont felé húzott egyenes metszéspontja a téglalap szélével.</summary>
    private static Point ClipToRect(Rect r, Point toward)
    {
        var c = Center(r);
        double dx = toward.X - c.X, dy = toward.Y - c.Y;
        if (Math.Abs(dx) < 0.001 && Math.Abs(dy) < 0.001) return c;
        double sx = Math.Abs(dx) < 0.001 ? double.MaxValue : (r.Width / 2) / Math.Abs(dx);
        double sy = Math.Abs(dy) < 0.001 ? double.MaxValue : (r.Height / 2) / Math.Abs(dy);
        double s = Math.Min(sx, sy);
        return new Point(c.X + dx * s, c.Y + dy * s);
    }

    // ------------------------------------------------------------- egér és billentyűzet

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (_model == null) return;

        var p = e.GetPosition(this);
        var hit = FindModelElement(e.OriginalSource as DependencyObject);

        switch (Mode)
        {
            case EditorMode.AddClass:
                if (hit == null) CreateClassAt(p);
                break;

            case EditorMode.AddRelationship:
                if (hit is UmlClass clicked) HandleRelationshipClick(clicked);
                else
                {
                    _relationSource = null;
                    Redraw();
                    StatusMessage?.Invoke("Kattints a FORRÁS osztályra. (Esc: mégse)");
                }
                break;

            default:
                if (hit is UmlClass c)
                {
                    if (e.ClickCount == 2)
                    {
                        ClassDoubleClicked?.Invoke(this, c);
                        break;
                    }
                    Select(c);
                    _dragging = c;
                    _dragOffset = p - new Point(c.X, c.Y);
                    CaptureMouse();
                }
                else
                {
                    Select(hit); // kapcsolat vagy null
                }
                break;
        }
        e.Handled = true;
    }

    private void CreateClassAt(Point p)
    {
        var baseName = _newClassKind switch
        {
            ClassKind.Interface => "IInterfesz",
            ClassKind.Enumeration => "Felsorolas",
            ClassKind.AbstractClass => "AbsztraktOsztaly",
            _ => "Osztaly"
        };
        var c = new UmlClass
        {
            Name = _model!.CreateUniqueClassName(baseName),
            Kind = _newClassKind,
            X = Snap(p.X),
            Y = Snap(p.Y)
        };
        _model.Classes.Add(c);
        FinishCreation();
        Select(c);
        StatusMessage?.Invoke($"„{c.Name}” létrehozva. A jobb oldali panelen szerkesztheted.");
    }

    private void HandleRelationshipClick(UmlClass clicked)
    {
        if (_relationSource == null)
        {
            _relationSource = clicked;
            Redraw();
            StatusMessage?.Invoke($"Forrás: {clicked.Name}. Most kattints a CÉL osztályra (önmagára is lehet).");
            return;
        }

        bool inheritance = _newRelationshipKind is RelationshipKind.Generalization or RelationshipKind.Realization;
        if (ReferenceEquals(_relationSource, clicked) && inheritance)
        {
            StatusMessage?.Invoke("Egy osztály nem örökölhet önmagától és nem valósíthatja meg önmagát. Válassz másik célt.");
            return;
        }

        var source = _relationSource;
        // Öröklésből és megvalósításból egy párra csak egy lehet; asszociációból, függőségből több is (más szereppel).
        if (inheritance && _model!.Relationships.Any(r => r.SourceId == source.Id && r.TargetId == clicked.Id && r.Kind == _newRelationshipKind))
        {
            StatusMessage?.Invoke("Ilyen öröklési/megvalósítási kapcsolat már létezik a két elem között.");
            _relationSource = null;
            Redraw();
            return;
        }

        var rel = new UmlRelationship
        {
            SourceId = source.Id,
            TargetId = clicked.Id,
            Kind = _newRelationshipKind,
            IsBidirectional = _newBidirectional && _newRelationshipKind == RelationshipKind.Association,
            TargetMultiplicity = _newRelationshipKind is RelationshipKind.Aggregation or RelationshipKind.Composition ? "0..*" : ""
        };
        _model!.Relationships.Add(rel);
        FinishCreation();
        Select(rel);
        StatusMessage?.Invoke(ReferenceEquals(source, clicked)
            ? $"Önmagába mutató {UmlFormat.KindName(rel.Kind).ToLowerInvariant()} létrehozva: {source.Name}."
            : $"{UmlFormat.KindName(rel.Kind)}{(rel.IsBidirectional ? " (kétirányú)" : "")} létrehozva: {source.Name} → {clicked.Name}.");
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);

        if (_dragging != null && e.LeftButton == MouseButtonState.Pressed)
        {
            double x = Math.Max(0, Snap(p.X - _dragOffset.X));
            double y = Math.Max(0, Snap(p.Y - _dragOffset.Y));
            if (x != _dragging.X) _dragging.X = x;
            if (y != _dragging.Y) _dragging.Y = y;
            return;
        }

        // „Gumiszalag” vonal kapcsolat létrehozásakor
        if (Mode == EditorMode.AddRelationship && _relationSource != null &&
            _bounds.TryGetValue(_relationSource.Id, out var srcRect))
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
                AddShape(_rubberBand, 100);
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
        if (_dragging != null)
        {
            _dragging = null;
            ReleaseMouseCapture();
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragging = null;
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

    /// <summary>Felfelé haladva megkeresi, melyik modellelemhez tartozik a kattintott vizuális elem.</summary>
    private object? FindModelElement(DependencyObject? d)
    {
        while (d != null && !ReferenceEquals(d, this))
        {
            if (d is FrameworkElement fe && fe.Tag is UmlClass or UmlRelationship)
                return ((FrameworkElement)d).Tag;
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private static double Snap(double v) => Math.Round(v / GridSize) * GridSize;

    // ------------------------------------------------------------- export

    /// <summary>A diagram mentése PNG képként (fehér háttérrel, kijelölés nélkül).</summary>
    public void ExportPng(string path)
    {
        var previousSelection = Selected;
        Selected = null;
        Background = Brushes.White;
        Redraw();
        UpdateLayout();
        try
        {
            double w = Math.Max(100, _bounds.Values.Select(b => b.Right).DefaultIfEmpty(0).Max() + 40);
            double h = Math.Max(100, _bounds.Values.Select(b => b.Bottom).DefaultIfEmpty(0).Max() + 40);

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
            Background = GridBrush;
            Selected = previousSelection;
            Redraw();
        }
    }

    // ------------------------------------------------------------- segédek

    private static Brush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }

    private static Brush CreateGridBrush()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 20, 20))));
        var lines = new GeometryGroup();
        lines.Children.Add(new LineGeometry(new Point(0, 0), new Point(20, 0)));
        lines.Children.Add(new LineGeometry(new Point(0, 0), new Point(0, 20)));
        group.Children.Add(new GeometryDrawing(null, new Pen(new SolidColorBrush(Color.FromRgb(236, 236, 236)), 1), lines));

        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 20, 20),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 20, 20),
            ViewboxUnits = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return brush;
    }
}
