using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using UmlModeler.Core;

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

    private static readonly IBrush SelectionBrush = new ImmutableSolidColorBrush(Color.FromRgb(0, 120, 215));
    private static readonly IBrush SourceBrush = Brushes.OrangeRed;
    private static readonly IBrush ClassFill = new ImmutableSolidColorBrush(Color.FromRgb(255, 251, 222));
    private static readonly IBrush AbstractFill = new ImmutableSolidColorBrush(Color.FromRgb(255, 240, 214));
    private static readonly IBrush InterfaceFill = new ImmutableSolidColorBrush(Color.FromRgb(226, 245, 226));
    private static readonly IBrush EnumFill = new ImmutableSolidColorBrush(Color.FromRgb(232, 232, 250));
    private static readonly IBrush LabelBackground = new ImmutableSolidColorBrush(Color.FromArgb(220, 255, 255, 255));

    private readonly Dictionary<string, Rect> _bounds = new();
    private UmlModel? _model;
    private UmlClass? _dragging;
    private Vector _dragOffset;
    private UmlClass? _relationSource;
    private Line? _rubberBand;
    private ClassKind _newClassKind;
    private RelationshipKind _newRelationshipKind;
    private bool _newBidirectional;

    public DiagramCanvas()
    {
        Background = Brushes.White;
        Focusable = true;
        ClipToBounds = true;
        Width = 1600;
        Height = 1000;
    }

    public EditorMode Mode { get; private set; } = EditorMode.Select;

    /// <summary>Látszik-e a háttér négyzetrácsa (PNG exportnál kikapcsoljuk).</summary>
    public bool ShowGrid { get; set; } = true;

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (ShowGrid) Av.DrawGrid(context, Bounds.Size);
    }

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
        Cursor = Av.Cross;
        StatusMessage?.Invoke($"Új {UmlFormat.KindName(kind).ToLowerInvariant()}: kattints a diagram egy üres pontjára. (Esc: mégse)");
        Redraw();
    }

    public void StartAddRelationship(RelationshipKind kind, bool bidirectional = false)
    {
        Mode = EditorMode.AddRelationship;
        _newRelationshipKind = kind;
        _newBidirectional = bidirectional;
        _relationSource = null;
        Cursor = Av.Cross;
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
            Av.Z(visual, ClassZIndex);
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

    private Control BuildClassVisual(UmlClass c)
    {
        bool selected = ReferenceEquals(Selected, c);
        bool isSource = ReferenceEquals(_relationSource, c);

        var panel = new StackPanel();

        var header = new StackPanel { Margin = new Thickness(8, 4, 8, 4) };
        var stereotype = UmlFormat.Stereotype(c.Kind);
        if (stereotype != null)
            header.Children.Add(MakeText(stereotype, 11, FontStyle.Normal, FontWeight.Normal, HorizontalAlignment.Center));
        bool italic = c.Kind is ClassKind.AbstractClass or ClassKind.Interface;
        header.Children.Add(MakeText(string.IsNullOrWhiteSpace(c.Name) ? "(névtelen)" : c.Name, 13,
            italic ? FontStyle.Italic : FontStyle.Normal, FontWeight.Bold, HorizontalAlignment.Center));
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
            Cursor = Mode == EditorMode.Select ? Av.SizeAll : Av.Hand,
            UseLayoutRounding = true
        };
    }

    private static Control Compartment(IEnumerable<(string Text, bool Underline, bool Italic)> lines)
    {
        var sp = new StackPanel { MinHeight = 10 };
        foreach (var (text, underline, italic) in lines)
        {
            var tb = MakeText(text, 12, italic ? FontStyle.Italic : FontStyle.Normal, FontWeight.Normal, HorizontalAlignment.Left);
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
        var dir = Av.Unit(ordered ? Av.Sub(cb, ca) : Av.Sub(ca, cb));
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

        var line = new Polyline { Points = new List<Point>(points), Stroke = stroke, StrokeThickness = thickness, Tag = r };
        if (r.Kind is RelationshipKind.Realization or RelationshipKind.Dependency)
            line.StrokeDashArray = Av.Dash(6, 3);
        AddShape(line, z);

        var start = points[0];
        var end = points[^1];
        var uStart = Av.Unit(Av.Sub(points[1], start));   // a vonal iránya a kezdőpontból kifelé
        var uEnd = Av.Unit(Av.Sub(end, points[^2]));      // a vonal iránya a végpontba befelé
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
            double len = Av.Dist(points[i + 1], points[i]);
            if (len > bestLength) { bestLength = len; best = i; }
        }
        var segment = Av.Unit(Av.Sub(points[best + 1], points[best]));
        var mid = new Point((points[best].X + points[best + 1].X) / 2, (points[best].Y + points[best + 1].Y) / 2);
        var name = r.Kind == RelationshipKind.Dependency && string.IsNullOrWhiteSpace(r.Name) ? "«use»" : r.Name;
        if (!string.IsNullOrWhiteSpace(name)) AddLabel(r, name, mid + new Vector(-segment.Y, segment.X) * 10, z, true);
        if (!string.IsNullOrWhiteSpace(r.SourceMultiplicity)) AddLabel(r, r.SourceMultiplicity, start + uStart * 28 - nStart * 12, z, false);
        if (!string.IsNullOrWhiteSpace(r.TargetMultiplicity)) AddLabel(r, r.TargetMultiplicity, end - uEnd * 28 - nEnd * 12, z, false);

        // Széles, átlátszó vonal a könnyebb kattintáshoz
        AddShape(new Polyline
        {
            Points = new List<Point>(points),
            Stroke = Brushes.Transparent,
            StrokeThickness = 10,
            Tag = r,
            Cursor = Av.Hand
        }, z);
    }

    private static Polyline OpenArrow(UmlRelationship r, Point tip, Vector u, IBrush stroke, double thickness)
    {
        var n = new Vector(-u.Y, u.X);
        return new Polyline
        {
            Points = new List<Point> { tip - u * 12 + n * 6, tip, tip - u * 12 - n * 6 },
            Stroke = stroke,
            StrokeThickness = thickness,
            Tag = r
        };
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

    private static Polygon Polygon(UmlRelationship r, IBrush stroke, IBrush fill, params Point[] points) =>
        new()
        {
            Points = new List<Point>(points),
            Stroke = stroke,
            Fill = fill,
            StrokeThickness = 1.2,
            Tag = r
        };

    private void AddShape(Control shape, int z)
    {
        Av.Z(shape, z);
        Children.Add(shape);
    }

    private void AddLabel(UmlRelationship r, string text, Point center, int z, bool italic)
    {
        var tb = MakeText(text, 11, italic ? FontStyle.Italic : FontStyle.Normal, FontWeight.Normal, HorizontalAlignment.Left);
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

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed) return;
        Focus();
        if (_model == null) return;

        var p = point.Position;
        var hit = FindModelElement(e.Source);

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
                    _dragOffset = Av.Sub(p, new Point(c.X, c.Y));
                    e.Pointer.Capture(this);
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

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetCurrentPoint(this);
        var p = point.Position;

        if (_dragging != null && point.Properties.IsLeftButtonPressed)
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
                _rubberBand = new Line
                {
                    Stroke = SourceBrush,
                    StrokeThickness = 1,
                    StrokeDashArray = Av.Dash(4, 2),
                    IsHitTestVisible = false
                };
                AddShape(_rubberBand, 100);
            }
            _rubberBand.StartPoint = Center(srcRect);
            _rubberBand.EndPoint = p;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragging != null)
        {
            _dragging = null;
            e.Pointer.Capture(null);
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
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
    private object? FindModelElement(object? source) =>
        Av.FindTag(source, this, t => t is UmlClass or UmlRelationship);

    private static double Snap(double v) => Math.Round(v / GridSize) * GridSize;

    // ------------------------------------------------------------- export

    /// <summary>A diagram mentése PNG képként (fehér háttérrel, kijelölés nélkül).</summary>
    public void ExportPng(string path)
    {
        var previousSelection = Selected;
        Selected = null;
        ShowGrid = false;
        Redraw();
        try
        {
            double w = Math.Max(100, _bounds.Values.Select(b => b.Right).DefaultIfEmpty(0).Max() + 40);
            double h = Math.Max(100, _bounds.Values.Select(b => b.Bottom).DefaultIfEmpty(0).Max() + 40);
            Av.SavePng(this, w, h, path);
        }
        finally
        {
            ShowGrid = true;
            Selected = previousSelection;
            Redraw();
        }
    }
}
