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
/// Aktivitásdiagram rajzfelülete: csomópontok, vezérlési folyamok és partíciók (úszósávok).
/// Felépítése megegyezik az állapotgépével: minden változáskor újrarajzol a modellből.
/// </summary>
public class ActivityDiagramCanvas : Canvas, IDiagramEditor
{
    private enum ActivityEditorMode { Select, AddNode, AddFlow }

    private const double GridSize = 10;
    private const double PartitionTop = 10;
    private const double PartitionHeaderHeight = 28;
    private const double BarWidth = 160;
    private const double BarHeight = 7;

    private static readonly Brush SelectionBrush = Freeze(new SolidColorBrush(Color.FromRgb(0, 120, 215)));
    private static readonly Brush SourceBrush = Brushes.OrangeRed;
    private static readonly Brush ActionFill = Freeze(new SolidColorBrush(Color.FromRgb(232, 242, 255)));
    private static readonly Brush PartitionHeaderFill = Freeze(new SolidColorBrush(Color.FromRgb(238, 238, 238)));
    private static readonly Brush PartitionLine = Freeze(new SolidColorBrush(Color.FromRgb(150, 150, 150)));
    private static readonly Brush LabelBackground = Freeze(new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)));

    private readonly Dictionary<string, Rect> _bounds = new();
    private ActivityEditorMode _mode = ActivityEditorMode.Select;
    private ActivityNodeKind _newNodeKind;
    private bool _newObjectFlow;
    private UmlActivityNode? _dragging;
    private Vector _dragOffset;
    private UmlActivityNode? _flowSource;
    private Shapes.Line? _rubberBand;

    public ActivityDiagramCanvas(UmlActivity activity)
    {
        Activity = activity;
        Background = DiagramCanvas.GridBrush;
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Width = 1600;
        Height = 1000;
        Redraw();
    }

    /// <summary>A megjelenített aktivitás.</summary>
    public UmlActivity Activity { get; }

    public object? Selected { get; private set; }

    public bool IsCreating => _mode != ActivityEditorMode.Select;

    public event EventHandler? SelectionChanged;
    public event EventHandler? ModeReset;
    public event EventHandler<UmlActivityNode>? NodeDoubleClicked;
    public event Action<string>? StatusMessage;

    // ------------------------------------------------------------------ módok

    public void StartAddNode(ActivityNodeKind kind)
    {
        _mode = ActivityEditorMode.AddNode;
        _newNodeKind = kind;
        _flowSource = null;
        Cursor = Cursors.Cross;
        StatusMessage?.Invoke($"Új {UmlFormat.KindName(kind).ToLowerInvariant()}: kattints a diagram egy üres pontjára. (Esc: mégse)");
        Redraw();
    }

    public void StartAddFlow(bool objectFlow = false)
    {
        _mode = ActivityEditorMode.AddFlow;
        _newObjectFlow = objectFlow;
        _flowSource = null;
        Cursor = Cursors.Cross;
        StatusMessage?.Invoke($"{(objectFlow ? "Objektumfolyam" : "Vezérlési folyam")}: kattints a FORRÁS csomópontra. (Esc: mégse)");
        Redraw();
    }

    public void SetSelectMode()
    {
        if (_mode == ActivityEditorMode.Select && _flowSource == null) return;
        _mode = ActivityEditorMode.Select;
        _flowSource = null;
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
        _mode = ActivityEditorMode.Select;
        _flowSource = null;
        Cursor = null;
        ModeReset?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Új partíció (úszósáv) hozzáadása a meglévők jobb oldalára.</summary>
    public void AddPartition()
    {
        var partition = new UmlPartition { Name = Activity.CreateUniquePartitionName("Sav") };
        Activity.Partitions.Add(partition);
        Select(partition);
        StatusMessage?.Invoke($"„{partition.Name}” sáv hozzáadva. A nevét és szélességét a jobb oldalon adhatod meg.");
    }

    /// <summary>A kijelölt partíció áthelyezése balra (-1) vagy jobbra (+1).</summary>
    public void MoveSelectedPartition(int delta)
    {
        if (Selected is not UmlPartition p) return;
        int index = Activity.Partitions.IndexOf(p);
        int target = index + delta;
        if (index < 0 || target < 0 || target >= Activity.Partitions.Count) return;
        Activity.Partitions.Move(index, target);
    }

    // ------------------------------------------------------------- kijelölés, törlés

    public void Select(object? item)
    {
        Selected = item;
        Redraw();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        if (item is UmlActivityNode n && _bounds.TryGetValue(n.Id, out var rect))
            BringIntoView(rect);
    }

    public void DeleteSelected()
    {
        switch (Selected)
        {
            case UmlActivityNode n:
                Activity.RemoveNode(n);
                StatusMessage?.Invoke($"„{n.Name}” törölve.");
                break;
            case UmlActivityFlow f:
                Activity.Flows.Remove(f);
                StatusMessage?.Invoke("Folyam törölve.");
                break;
            case UmlPartition p:
                Activity.Partitions.Remove(p);
                StatusMessage?.Invoke("Sáv törölve (a csomópontok megmaradtak).");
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

        // 1. Csomópontok (a méretük kell a folyamokhoz és a sávok magasságához)
        foreach (var n in Activity.Nodes)
        {
            var visual = BuildNodeVisual(n);
            SetLeft(visual, n.X);
            SetTop(visual, n.Y);
            SetZIndex(visual, 10);
            Children.Add(visual);
            visual.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _bounds[n.Id] = new Rect(n.X, n.Y, visual.DesiredSize.Width, visual.DesiredSize.Height);
        }

        double contentBottom = _bounds.Values.Select(b => b.Bottom).DefaultIfEmpty(200).Max() + 60;

        // 2. Partíciók (leghátul)
        DrawPartitions(contentBottom);

        // 3. Folyamok: az azonos csomópontpár közöttieket széthúzzuk
        foreach (var group in Activity.Flows.Where(f => f.SourceId != f.TargetId).GroupBy(PairKey))
        {
            var list = group.ToList();
            for (int i = 0; i < list.Count; i++)
                DrawFlow(list[i], (i - (list.Count - 1) / 2.0) * 20);
        }

        double right = Math.Max(
            _bounds.Values.Select(b => b.Right).DefaultIfEmpty(0).Max(),
            UmlActivity.PartitionsLeft + Activity.Partitions.Sum(p => p.Width));
        Width = Math.Max(1600, right + 400);
        Height = Math.Max(1000, contentBottom + 300);
    }

    private void DrawPartitions(double bottom)
    {
        double left = UmlActivity.PartitionsLeft;
        foreach (var p in Activity.Partitions)
        {
            bool selected = ReferenceEquals(Selected, p);
            var stroke = selected ? SelectionBrush : PartitionLine;

            var lane = new Shapes.Rectangle
            {
                Width = p.Width,
                Height = bottom - PartitionTop,
                Stroke = stroke,
                StrokeThickness = selected ? 2 : 1,
                IsHitTestVisible = false
            };
            SetLeft(lane, left);
            SetTop(lane, PartitionTop);
            AddShape(lane, 0);

            var header = new Border
            {
                Width = p.Width,
                Height = PartitionHeaderHeight,
                Background = PartitionHeaderFill,
                BorderBrush = stroke,
                BorderThickness = new Thickness(selected ? 2 : 1),
                Tag = p,
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(p.Name) ? "(névtelen sáv)" : p.Name,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontFamily = new FontFamily("Segoe UI")
                }
            };
            SetLeft(header, left);
            SetTop(header, PartitionTop);
            AddShape(header, 1);

            left += p.Width;
        }
    }

    private FrameworkElement BuildNodeVisual(UmlActivityNode n)
    {
        bool selected = ReferenceEquals(Selected, n);
        bool isSource = ReferenceEquals(_flowSource, n);
        var border = selected ? SelectionBrush : isSource ? SourceBrush : Brushes.Black;
        double thickness = selected || isSource ? 2.5 : 1.2;
        var cursor = _mode == ActivityEditorMode.Select ? Cursors.SizeAll : Cursors.Hand;
        var tip = $"{n.Name} ({UmlFormat.KindName(n.Kind).ToLowerInvariant()})";

        switch (n.Kind)
        {
            case ActivityNodeKind.Initial:
                return new Shapes.Ellipse
                {
                    Width = 22, Height = 22, Fill = Brushes.Black,
                    Stroke = selected || isSource ? border : null, StrokeThickness = thickness,
                    Tag = n, Cursor = cursor, ToolTip = tip
                };

            case ActivityNodeKind.Final:
            {
                var grid = new Grid { Width = 28, Height = 28, Tag = n, Cursor = cursor, ToolTip = tip };
                grid.Children.Add(new Shapes.Ellipse { Stroke = border, StrokeThickness = thickness + 0.3, Fill = Brushes.White });
                grid.Children.Add(new Shapes.Ellipse { Width = 16, Height = 16, Fill = Brushes.Black });
                return grid;
            }

            case ActivityNodeKind.FlowFinal:
            {
                var grid = new Grid { Width = 26, Height = 26, Tag = n, Cursor = cursor, ToolTip = tip };
                grid.Children.Add(new Shapes.Ellipse { Stroke = border, StrokeThickness = thickness, Fill = Brushes.White });
                grid.Children.Add(new Shapes.Line { X1 = 6, Y1 = 6, X2 = 20, Y2 = 20, Stroke = border, StrokeThickness = thickness });
                grid.Children.Add(new Shapes.Line { X1 = 20, Y1 = 6, X2 = 6, Y2 = 20, Stroke = border, StrokeThickness = thickness });
                return grid;
            }

            case ActivityNodeKind.Decision:
            case ActivityNodeKind.Merge:
                return new Shapes.Polygon
                {
                    Points = new PointCollection { new Point(18, 0), new Point(36, 18), new Point(18, 36), new Point(0, 18) },
                    Width = 36, Height = 36,
                    Fill = Brushes.White, Stroke = border, StrokeThickness = thickness,
                    Tag = n, Cursor = cursor, ToolTip = tip
                };

            case ActivityNodeKind.Fork:
            case ActivityNodeKind.Join:
                return new Shapes.Rectangle
                {
                    Width = n.IsVertical ? BarHeight : BarWidth,
                    Height = n.IsVertical ? BarWidth : BarHeight,
                    Fill = selected || isSource ? border : Brushes.Black,
                    Tag = n, Cursor = cursor, ToolTip = tip
                };

            case ActivityNodeKind.SendSignal:
            case ActivityNodeKind.AcceptEvent:
                return EventShape(n, border, thickness, cursor);

            case ActivityNodeKind.TimeEvent:
            {
                // Homokóra a név fölött
                var panel = new StackPanel { Background = Brushes.Transparent, Tag = n, Cursor = cursor, ToolTip = tip };
                panel.Children.Add(new Shapes.Polygon
                {
                    Points = new PointCollection { new Point(0, 0), new Point(22, 0), new Point(0, 28), new Point(22, 28) },
                    Width = 22, Height = 28,
                    Fill = Brushes.White, Stroke = border, StrokeThickness = thickness,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                panel.Children.Add(MakeText(string.IsNullOrWhiteSpace(n.Name) ? "(időesemény)" : n.Name, 11, FontWeights.Normal, new Thickness(2, 2, 2, 0)));
                return panel;
            }

            case ActivityNodeKind.Object:
                return new Border
                {
                    Child = MakeText(string.IsNullOrWhiteSpace(n.Name) ? "(névtelen)" : n.Name, 12, FontWeights.Normal, new Thickness(12, 8, 12, 8)),
                    Background = Brushes.White,
                    BorderBrush = border,
                    BorderThickness = new Thickness(thickness),
                    MinWidth = 90,
                    Tag = n, Cursor = cursor
                };

            default: // Action
                return new Border
                {
                    Child = MakeText(string.IsNullOrWhiteSpace(n.Name) ? "(névtelen)" : n.Name, 12, FontWeights.SemiBold, new Thickness(14, 9, 14, 9)),
                    Background = ActionFill,
                    BorderBrush = border,
                    BorderThickness = new Thickness(thickness),
                    CornerRadius = new CornerRadius(14),
                    MinWidth = 110,
                    MaxWidth = 220,
                    Tag = n, Cursor = cursor,
                    SnapsToDevicePixels = true
                };
        }
    }

    /// <summary>
    /// Jelküldés: jobbra mutató ötszög; jelfogadás: bal oldalán befelé bevágott téglalap (UML jelölés).
    /// </summary>
    private static FrameworkElement EventShape(UmlActivityNode n, Brush border, double thickness, Cursor cursor)
    {
        var text = MakeText(string.IsNullOrWhiteSpace(n.Name) ? "(névtelen)" : n.Name, 12, FontWeights.SemiBold, new Thickness(0));
        text.TextWrapping = TextWrapping.NoWrap;
        text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = Math.Max(110, text.DesiredSize.Width + 40);
        double h = Math.Max(38, text.DesiredSize.Height + 18);
        const double notch = 14;

        var points = n.Kind == ActivityNodeKind.SendSignal
            ? new PointCollection { new Point(0, 0), new Point(w - notch, 0), new Point(w, h / 2), new Point(w - notch, h), new Point(0, h) }
            : new PointCollection { new Point(0, 0), new Point(w, 0), new Point(w, h), new Point(0, h), new Point(notch, h / 2) };

        var grid = new Grid { Width = w, Height = h, Tag = n, Cursor = cursor, ToolTip = UmlFormat.KindName(n.Kind) };
        grid.Children.Add(new Shapes.Polygon { Points = points, Fill = ActionFill, Stroke = border, StrokeThickness = thickness });
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.VerticalAlignment = VerticalAlignment.Center;
        text.Margin = n.Kind == ActivityNodeKind.SendSignal ? new Thickness(0, 0, notch, 0) : new Thickness(notch, 0, 0, 0);
        grid.Children.Add(text);
        return grid;
    }

    private static TextBlock MakeText(string text, double size, FontWeight weight, Thickness margin) =>
        new()
        {
            Text = text,
            FontSize = size,
            FontWeight = weight,
            Margin = margin,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            FontFamily = new FontFamily("Segoe UI")
        };

    private static string PairKey(UmlActivityFlow f) =>
        string.CompareOrdinal(f.SourceId, f.TargetId) < 0 ? f.SourceId + "|" + f.TargetId : f.TargetId + "|" + f.SourceId;

    private void DrawFlow(UmlActivityFlow f, double offset)
    {
        var source = Activity.FindNode(f.SourceId);
        var target = Activity.FindNode(f.TargetId);
        if (source == null || target == null ||
            !_bounds.TryGetValue(source.Id, out var a) || !_bounds.TryGetValue(target.Id, out var b)) return;

        bool selected = ReferenceEquals(Selected, f);
        var stroke = selected ? SelectionBrush : Brushes.Black;
        int z = selected ? 6 : 4;

        var ca = Center(a);
        var cb = Center(b);
        bool ordered = string.CompareOrdinal(f.SourceId, f.TargetId) < 0;
        var dir = ordered ? cb - ca : ca - cb;
        if (dir.Length < 0.001) dir = new Vector(1, 0);
        dir.Normalize();
        var canonicalNormal = new Vector(-dir.Y, dir.X);

        var shiftedA = ca + canonicalNormal * offset;
        var shiftedB = cb + canonicalNormal * offset;
        var pa = BoundaryPoint(source, a, shiftedA, shiftedB);
        var pb = BoundaryPoint(target, b, shiftedB, shiftedA);

        var u = pb - pa;
        if (u.Length < 0.001) u = new Vector(1, 0);
        u.Normalize();
        var n = new Vector(-u.Y, u.X);

        var line = new Shapes.Line
        {
            X1 = pa.X, Y1 = pa.Y, X2 = pb.X, Y2 = pb.Y,
            Stroke = stroke, StrokeThickness = selected ? 2 : 1.2, Tag = f
        };
        // Az objektumfolyamot szaggatott vonal különbözteti meg a vezérlési folyamtól.
        if (f.Kind == ActivityFlowKind.Object) line.StrokeDashArray = new DoubleCollection { 5, 3 };
        AddShape(line, z);
        AddShape(new Shapes.Polyline
        {
            Points = new PointCollection { pb - u * 12 + n * 6, pb, pb - u * 12 - n * 6 },
            Stroke = stroke, StrokeThickness = selected ? 2 : 1.2, Tag = f
        }, z);

        var label = UmlFormat.FlowLabel(f);
        if (label.Length > 0)
        {
            // Döntésből induló ágnál a felirat a forrás közelébe kerül, ahogy szokás.
            double t = source.Kind == ActivityNodeKind.Decision ? 0.3 : 0.5;
            var anchor = new Point(pa.X + (pb.X - pa.X) * t, pa.Y + (pb.Y - pa.Y) * t);
            AddLabel(f, label, anchor + canonicalNormal * (offset < 0 ? -12 : 12), z);
        }

        AddShape(new Shapes.Line
        {
            X1 = pa.X, Y1 = pa.Y, X2 = pb.X, Y2 = pb.Y,
            Stroke = Brushes.Transparent, StrokeThickness = 10, Tag = f, Cursor = Cursors.Hand
        }, z);
    }

    private void AddShape(UIElement shape, int z)
    {
        SetZIndex(shape, z);
        Children.Add(shape);
    }

    private void AddLabel(UmlActivityFlow f, string text, Point center, int z)
    {
        var tb = MakeText(text, 11, FontWeights.Normal, new Thickness(0));
        tb.TextWrapping = TextWrapping.NoWrap;
        tb.FontStyle = FontStyles.Italic;
        tb.Background = LabelBackground;
        tb.Padding = new Thickness(2, 0, 2, 0);
        tb.Tag = f;
        tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SetLeft(tb, center.X - tb.DesiredSize.Width / 2);
        SetTop(tb, center.Y - tb.DesiredSize.Height / 2);
        AddShape(tb, z + 1);
    }

    private static Point Center(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    /// <summary>A folyam végpontja a csomópont alakzatának szélén.</summary>
    private static Point BoundaryPoint(UmlActivityNode node, Rect r, Point origin, Point toward)
    {
        var c = Center(r);
        switch (node.Kind)
        {
            case ActivityNodeKind.Initial:
            case ActivityNodeKind.Final:
            case ActivityNodeKind.FlowFinal:
            {
                var v = toward - c;
                if (v.Length < 0.001) return c;
                v.Normalize();
                return c + v * (r.Width / 2);
            }
            case ActivityNodeKind.Decision:
            case ActivityNodeKind.Merge:
            {
                double dx = toward.X - c.X, dy = toward.Y - c.Y;
                double k = Math.Abs(dx) / (r.Width / 2) + Math.Abs(dy) / (r.Height / 2);
                return k < 0.001 ? c : new Point(c.X + dx / k, c.Y + dy / k);
            }
            default:
            {
                // Téglalap (akció, objektum, fork/join sáv): az eltolt kiindulópontból induló sugár kilépési pontja.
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
            case ActivityEditorMode.AddNode:
                if (hit is null or UmlPartition) CreateNodeAt(p);
                break;

            case ActivityEditorMode.AddFlow:
                if (hit is UmlActivityNode clicked) HandleFlowClick(clicked);
                else
                {
                    _flowSource = null;
                    Redraw();
                    StatusMessage?.Invoke("Kattints a FORRÁS csomópontra. (Esc: mégse)");
                }
                break;

            default:
                if (hit is UmlActivityNode node)
                {
                    if (e.ClickCount == 2)
                    {
                        NodeDoubleClicked?.Invoke(this, node);
                        break;
                    }
                    Select(node);
                    _dragging = node;
                    _dragOffset = p - new Point(node.X, node.Y);
                    CaptureMouse();
                }
                else
                {
                    Select(hit);
                }
                break;
        }
        e.Handled = true;
    }

    private void CreateNodeAt(Point p)
    {
        var baseName = _newNodeKind switch
        {
            ActivityNodeKind.Initial => "Kezdo",
            ActivityNodeKind.Object => "Objektum",
            ActivityNodeKind.Decision => "Dontes",
            ActivityNodeKind.Merge => "Osszevonas",
            ActivityNodeKind.Fork => "Elagaztatas",
            ActivityNodeKind.Join => "Szinkronizacio",
            ActivityNodeKind.Final => "Vege",
            ActivityNodeKind.FlowFinal => "FolyamVege",
            ActivityNodeKind.SendSignal => "JelKuldes",
            ActivityNodeKind.AcceptEvent => "JelFogadas",
            ActivityNodeKind.TimeEvent => "Idoesemeny",
            _ => "Akcio"
        };
        var node = new UmlActivityNode
        {
            Name = Activity.CreateUniqueNodeName(baseName),
            Kind = _newNodeKind,
            X = Snap(p.X),
            Y = Snap(p.Y)
        };
        Activity.Nodes.Add(node);
        FinishCreation();
        Select(node);
        StatusMessage?.Invoke($"„{node.Name}” létrehozva. A jobb oldali panelen átnevezheted.");
    }

    private void HandleFlowClick(UmlActivityNode clicked)
    {
        if (_flowSource == null)
        {
            if (clicked.Kind is ActivityNodeKind.Final or ActivityNodeKind.FlowFinal)
            {
                StatusMessage?.Invoke("Végcsomópontból nem indulhat folyam. Válassz másik forrást.");
                return;
            }
            _flowSource = clicked;
            Redraw();
            StatusMessage?.Invoke($"Forrás: {clicked.Name}. Most kattints a CÉL csomópontra.");
            return;
        }

        var source = _flowSource;
        if (ReferenceEquals(source, clicked))
        {
            StatusMessage?.Invoke("Egy csomópont nem köthető önmagához. Válassz másik célt.");
            return;
        }
        if (clicked.Kind == ActivityNodeKind.Initial)
        {
            StatusMessage?.Invoke("Kezdőcsomópontba nem vezethet folyam. Válassz másik célt.");
            return;
        }

        var flow = new UmlActivityFlow
        {
            SourceId = source.Id,
            TargetId = clicked.Id,
            Guard = source.Kind == ActivityNodeKind.Decision ? "feltétel" : "",
            // Objektumcsomóponthoz kapcsolódó folyam automatikusan objektumfolyam.
            Kind = _newObjectFlow || source.Kind == ActivityNodeKind.Object || clicked.Kind == ActivityNodeKind.Object
                ? ActivityFlowKind.Object
                : ActivityFlowKind.Control
        };
        Activity.Flows.Add(flow);
        FinishCreation();
        Select(flow);
        StatusMessage?.Invoke($"Folyam létrehozva: {source.Name} → {clicked.Name}.");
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

        if (_mode == ActivityEditorMode.AddFlow && _flowSource != null &&
            _bounds.TryGetValue(_flowSource.Id, out var srcRect))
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

    private object? FindModelElement(DependencyObject? d)
    {
        while (d != null && !ReferenceEquals(d, this))
        {
            if (d is FrameworkElement { Tag: UmlActivityNode or UmlActivityFlow or UmlPartition } fe)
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
            double w = Math.Max(
                _bounds.Values.Select(b => b.Right).DefaultIfEmpty(100).Max(),
                UmlActivity.PartitionsLeft + Activity.Partitions.Sum(p => p.Width)) + 40;
            double h = _bounds.Values.Select(b => b.Bottom).DefaultIfEmpty(200).Max() + 80;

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
