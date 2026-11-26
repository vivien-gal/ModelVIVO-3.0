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
/// Szekvenciadiagram rajzfelülete. Az életvonalak vízszintes helyét a felhasználó adja meg (húzással),
/// az üzenetek függőleges helyét a sorrendjük határozza meg. Az aktivációs sávokat a hívások és
/// válaszok alapján automatikusan számolja.
/// </summary>
public class SequenceDiagramCanvas : Canvas, IDiagramEditor
{
    private enum SequenceEditorMode { Select, AddLifeline, AddMessage, AddFragment }

    private const double HeaderTop = 20;
    private const double FirstMessageY = 110;
    private const double RowHeight = 46;
    private const double SelfLoopWidth = 40;
    private const double SelfLoopDrop = 18;
    private const double ActivationHalfWidth = 5;
    private const double GridSize = 10;

    private static readonly Brush SelectionBrush = Freeze(new SolidColorBrush(Color.FromRgb(0, 120, 215)));
    private static readonly Brush SourceBrush = Brushes.OrangeRed;
    private static readonly Brush HeaderFill = Freeze(new SolidColorBrush(Color.FromRgb(255, 251, 222)));
    private static readonly Brush ActivationFill = Freeze(new SolidColorBrush(Color.FromRgb(235, 235, 235)));
    private static readonly Brush FragmentStroke = Freeze(new SolidColorBrush(Color.FromRgb(90, 90, 90)));
    private static readonly Brush LabelBackground = Freeze(new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)));

    private readonly UmlModel _model;
    private readonly Dictionary<string, LifelineLayout> _layout = new();
    private readonly List<Activation> _activations = new();

    private SequenceEditorMode _mode = SequenceEditorMode.Select;
    private LifelineKind _newLifelineKind;
    private MessageKind _newMessageKind;
    private FragmentKind _newFragmentKind;
    private UmlLifeline? _messageSource;
    private double _messageSourceY;
    private UmlMessage? _fragmentStart;
    private UmlLifeline? _draggingLifeline;
    private double _dragOffsetX;
    private UmlMessage? _draggingMessage;
    private Shapes.Line? _rubberBand;

    public SequenceDiagramCanvas(UmlSequenceDiagram diagram, UmlModel model)
    {
        Diagram = diagram;
        _model = model;
        Background = DiagramCanvas.GridBrush;
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Width = 1600;
        Height = 1000;
        Redraw();
    }

    /// <summary>A megjelenített szekvenciadiagram.</summary>
    public UmlSequenceDiagram Diagram { get; }

    public object? Selected { get; private set; }

    public bool IsCreating => _mode != SequenceEditorMode.Select;

    public event EventHandler? SelectionChanged;
    public event EventHandler? ModeReset;
    public event EventHandler<UmlLifeline>? LifelineDoubleClicked;
    public event Action<string>? StatusMessage;

    // ------------------------------------------------------------------ elrendezési segédtípusok

    /// <summary>Egy életvonal kiszámolt elrendezése (a rajzolás idejére).</summary>
    private sealed class LifelineLayout
    {
        public double CenterX;
        public double HeaderTop;
        public double HeaderWidth;
        public double HeaderHeight;
        public double LineBottom;
        public double HeaderBottom => HeaderTop + HeaderHeight;
    }

    /// <summary>Aktivációs sáv (végrehajtási előfordulás) egy életvonalon.</summary>
    private sealed class Activation
    {
        public string LifelineId = "";
        public double Start;
        public double End = double.NaN;
        public int Depth;
    }

    private static double MessageY(int index) => FirstMessageY + index * RowHeight;

    // ------------------------------------------------------------------ módok

    public void StartAddLifeline(LifelineKind kind)
    {
        BeginMode(SequenceEditorMode.AddLifeline);
        _newLifelineKind = kind;
        StatusMessage?.Invoke($"Új {UmlFormat.KindName(kind).ToLowerInvariant()}: kattints oda, ahová az életvonalat szeretnéd. (Esc: mégse)");
    }

    public void StartAddMessage(MessageKind kind)
    {
        BeginMode(SequenceEditorMode.AddMessage);
        _newMessageKind = kind;
        StatusMessage?.Invoke($"{UmlFormat.KindName(kind)}: kattints a KÜLDŐ életvonalra azon a magasságon, ahová az üzenetet be akarod szúrni. (Esc: mégse)");
    }

    public void StartAddFragment(FragmentKind kind)
    {
        BeginMode(SequenceEditorMode.AddFragment);
        _newFragmentKind = kind;
        StatusMessage?.Invoke($"{UmlFormat.Keyword(kind)} fragmens: kattints az ELSŐ üzenetre, amelyet keretbe foglal. (Esc: mégse)");
    }

    private void BeginMode(SequenceEditorMode mode)
    {
        _mode = mode;
        _messageSource = null;
        _fragmentStart = null;
        Cursor = Cursors.Cross;
        Redraw();
    }

    public void SetSelectMode()
    {
        if (_mode == SequenceEditorMode.Select && _messageSource == null && _fragmentStart == null) return;
        _mode = SequenceEditorMode.Select;
        _messageSource = null;
        _fragmentStart = null;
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
        _mode = SequenceEditorMode.Select;
        _messageSource = null;
        _fragmentStart = null;
        Cursor = null;
        ModeReset?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------- kijelölés, törlés

    public void Select(object? item)
    {
        Selected = item;
        Redraw();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void DeleteSelected()
    {
        switch (Selected)
        {
            case UmlLifeline l:
                Diagram.RemoveLifeline(l);
                StatusMessage?.Invoke("Életvonal törölve (a hozzá tartozó üzenetekkel együtt).");
                break;
            case UmlMessage m:
                Diagram.RemoveMessage(m);
                StatusMessage?.Invoke("Üzenet törölve.");
                break;
            case UmlFragment f:
                Diagram.Fragments.Remove(f);
                StatusMessage?.Invoke("Fragmens törölve (az üzenetei megmaradtak).");
                break;
            default:
                return;
        }
        Select(null);
    }

    /// <summary>A kijelölt üzenet áthelyezése egy sorral feljebb (-1) vagy lejjebb (+1).</summary>
    public void MoveSelectedMessage(int delta)
    {
        if (Selected is not UmlMessage m) return;
        int index = Diagram.IndexOf(m.Id);
        int target = index + delta;
        if (index < 0 || target < 0 || target >= Diagram.Messages.Count) return;
        Diagram.Messages.Move(index, target);
    }

    // ------------------------------------------------------------- rajzolás

    public void Redraw()
    {
        Children.Clear();
        _layout.Clear();
        _rubberBand = null;

        int count = Diagram.Messages.Count;
        double diagramBottom = MessageY(Math.Max(count, 1)) + 10;

        // 1. Életvonal-fejlécek (méret, létrehozás és megszüntetés figyelembevételével)
        var headers = new Dictionary<string, FrameworkElement>();
        foreach (var l in Diagram.Lifelines)
        {
            var header = BuildHeader(l);
            header.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = header.DesiredSize;

            double top = HeaderTop;
            int createIndex = IndexOfFirst(m => m.Kind == MessageKind.Create && m.TargetId == l.Id);
            if (createIndex >= 0) top = MessageY(createIndex) - size.Height / 2;

            double bottom = diagramBottom;
            int destroyIndex = IndexOfFirst(m => m.Kind == MessageKind.Destroy && m.TargetId == l.Id);
            if (destroyIndex >= 0) bottom = MessageY(destroyIndex);

            _layout[l.Id] = new LifelineLayout
            {
                CenterX = l.X,
                HeaderTop = top,
                HeaderWidth = size.Width,
                HeaderHeight = size.Height,
                LineBottom = Math.Max(bottom, top + size.Height + 10)
            };
            headers[l.Id] = header;
        }

        ComputeActivations();

        // 2. Fragmensek (leghátul)
        foreach (var f in Diagram.Fragments) DrawFragment(f);

        // 3. Életvonalak szaggatott vonala és a megszüntetés jele
        foreach (var l in Diagram.Lifelines)
        {
            var lay = _layout[l.Id];
            bool selected = ReferenceEquals(Selected, l);
            var line = new Shapes.Line
            {
                X1 = lay.CenterX, Y1 = lay.HeaderBottom, X2 = lay.CenterX, Y2 = lay.LineBottom,
                Stroke = selected ? SelectionBrush : Brushes.Gray,
                StrokeThickness = selected ? 1.5 : 1,
                StrokeDashArray = new DoubleCollection { 5, 4 },
                Tag = l
            };
            AddShape(line, 1);
            AddShape(new Shapes.Line
            {
                X1 = lay.CenterX, Y1 = lay.HeaderBottom, X2 = lay.CenterX, Y2 = lay.LineBottom,
                Stroke = Brushes.Transparent, StrokeThickness = 14, Tag = l, Cursor = Cursors.Hand
            }, 2);

            if (IndexOfFirst(m => m.Kind == MessageKind.Destroy && m.TargetId == l.Id) >= 0)
            {
                var y = lay.LineBottom;
                AddShape(new Shapes.Line { X1 = lay.CenterX - 9, Y1 = y - 9, X2 = lay.CenterX + 9, Y2 = y + 9, Stroke = Brushes.Black, StrokeThickness = 2, Tag = l }, 6);
                AddShape(new Shapes.Line { X1 = lay.CenterX - 9, Y1 = y + 9, X2 = lay.CenterX + 9, Y2 = y - 9, Stroke = Brushes.Black, StrokeThickness = 2, Tag = l }, 6);
            }
        }

        // 4. Aktivációs sávok
        foreach (var a in _activations)
        {
            if (!_layout.TryGetValue(a.LifelineId, out var lay)) continue;
            var rect = new Shapes.Rectangle
            {
                Width = ActivationHalfWidth * 2,
                Height = Math.Max(6, a.End - a.Start),
                Fill = ActivationFill,
                Stroke = Brushes.Black,
                StrokeThickness = 1,
                Tag = Diagram.FindLifeline(a.LifelineId)
            };
            SetLeft(rect, lay.CenterX - ActivationHalfWidth + a.Depth * ActivationHalfWidth);
            SetTop(rect, a.Start);
            AddShape(rect, 3 + a.Depth);
        }

        // 5. Üzenetek
        for (int i = 0; i < count; i++) DrawMessage(Diagram.Messages[i], i);

        // 6. Fejlécek (legelöl)
        foreach (var l in Diagram.Lifelines)
        {
            var lay = _layout[l.Id];
            var header = headers[l.Id];
            SetLeft(header, lay.CenterX - lay.HeaderWidth / 2);
            SetTop(header, lay.HeaderTop);
            AddShape(header, 20);
        }

        double right = _layout.Values.Select(v => v.CenterX + v.HeaderWidth / 2).DefaultIfEmpty(0).Max();
        Width = Math.Max(1600, right + 400);
        Height = Math.Max(1000, diagramBottom + 300);
    }

    private int IndexOfFirst(Func<UmlMessage, bool> predicate)
    {
        for (int i = 0; i < Diagram.Messages.Count; i++)
            if (predicate(Diagram.Messages[i])) return i;
        return -1;
    }

    private FrameworkElement BuildHeader(UmlLifeline l)
    {
        bool selected = ReferenceEquals(Selected, l);
        bool isSource = ReferenceEquals(_messageSource, l);
        var stroke = selected ? SelectionBrush : isSource ? SourceBrush : Brushes.Black;
        double thickness = selected || isSource ? 2 : 1;
        var label = UmlFormat.Lifeline(l, _model);
        var cursor = _mode == SequenceEditorMode.Select ? Cursors.SizeWE : Cursors.Hand;

        if (l.Kind == LifelineKind.Actor)
        {
            // Pálcikaember a név fölött
            var figure = new GeometryGroup();
            figure.Children.Add(new EllipseGeometry(new Point(15, 7), 6, 6));
            figure.Children.Add(new LineGeometry(new Point(15, 13), new Point(15, 27)));
            figure.Children.Add(new LineGeometry(new Point(5, 18), new Point(25, 18)));
            figure.Children.Add(new LineGeometry(new Point(15, 27), new Point(7, 38)));
            figure.Children.Add(new LineGeometry(new Point(15, 27), new Point(23, 38)));

            var panel = new StackPanel { Background = Brushes.Transparent, Tag = l, Cursor = cursor };
            panel.Children.Add(new Shapes.Path
            {
                Data = figure,
                Stroke = stroke,
                StrokeThickness = thickness + 0.3,
                Fill = Brushes.White,
                Width = 30,
                Height = 40,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            panel.Children.Add(MakeText(label, 12, FontWeights.SemiBold, new Thickness(4, 2, 4, 0)));
            return panel;
        }

        return new Border
        {
            Child = MakeText(label, 12, FontWeights.SemiBold, new Thickness(12, 7, 12, 7)),
            Background = HeaderFill,
            BorderBrush = stroke,
            BorderThickness = new Thickness(thickness),
            MinWidth = 90,
            Tag = l,
            Cursor = cursor,
            SnapsToDevicePixels = true
        };
    }

    private static TextBlock MakeText(string text, double size, FontWeight weight, Thickness margin) =>
        new()
        {
            Text = text,
            FontSize = size,
            FontWeight = weight,
            Margin = margin,
            HorizontalAlignment = HorizontalAlignment.Center,
            FontFamily = new FontFamily("Segoe UI")
        };

    /// <summary>
    /// Aktivációs sávok kiszámítása: szinkron hívás a hívottnál sávot nyit, a válasz lezárja.
    /// A hívó is kap sávot, ha éppen nem aktív (ő kezdeményezi az interakciót).
    /// </summary>
    private void ComputeActivations()
    {
        _activations.Clear();
        var stacks = new Dictionary<string, Stack<Activation>>();
        var lastInvolvement = new Dictionary<string, double>();

        Stack<Activation> StackOf(string id)
        {
            if (!stacks.TryGetValue(id, out var s)) stacks[id] = s = new Stack<Activation>();
            return s;
        }

        Activation Open(string lifelineId, double y)
        {
            var stack = StackOf(lifelineId);
            var a = new Activation { LifelineId = lifelineId, Start = y, Depth = stack.Count };
            stack.Push(a);
            _activations.Add(a);
            return a;
        }

        for (int i = 0; i < Diagram.Messages.Count; i++)
        {
            var m = Diagram.Messages[i];
            double y = MessageY(i);
            bool self = m.SourceId == m.TargetId;
            lastInvolvement[m.SourceId] = y + (self ? SelfLoopDrop : 0);
            lastInvolvement[m.TargetId] = y + (self ? SelfLoopDrop : 0);

            switch (m.Kind)
            {
                case MessageKind.Synchronous when self:
                {
                    if (StackOf(m.SourceId).Count == 0) Open(m.SourceId, y - 8);
                    var nested = new Activation
                    {
                        LifelineId = m.SourceId,
                        Start = y + SelfLoopDrop,
                        End = y + SelfLoopDrop + 18,
                        Depth = StackOf(m.SourceId).Count
                    };
                    _activations.Add(nested);
                    break;
                }
                case MessageKind.Synchronous:
                    if (StackOf(m.SourceId).Count == 0) Open(m.SourceId, y - 8);
                    Open(m.TargetId, y);
                    break;
                case MessageKind.Reply:
                    if (StackOf(m.SourceId).Count > 0) StackOf(m.SourceId).Pop().End = y;
                    break;
                case MessageKind.Destroy:
                    while (StackOf(m.TargetId).Count > 0) StackOf(m.TargetId).Pop().End = y;
                    break;
            }
        }

        // A nyitva maradt sávok az életvonal utolsó üzenetéig tartanak.
        foreach (var a in _activations.Where(a => double.IsNaN(a.End)))
        {
            double last = lastInvolvement.TryGetValue(a.LifelineId, out var v) ? v : a.Start;
            a.End = Math.Max(a.Start + 20, last + 12);
        }
    }

    /// <summary>Az üzenet végpontjának x koordinátája: az aktivációs sáv széle, ha van, különben a középvonal.</summary>
    private double EdgeX(string lifelineId, double y, bool towardRight)
    {
        if (!_layout.TryGetValue(lifelineId, out var lay)) return 0;
        int depth = _activations.Count(a => a.LifelineId == lifelineId && a.Start <= y + 0.5 && a.End >= y - 0.5);
        if (depth == 0) return lay.CenterX;
        double offset = (depth - 1) * ActivationHalfWidth;
        return lay.CenterX + offset + (towardRight ? ActivationHalfWidth : -ActivationHalfWidth);
    }

    private void DrawMessage(UmlMessage m, int index)
    {
        if (!_layout.TryGetValue(m.SourceId, out var src) || !_layout.TryGetValue(m.TargetId, out var tgt)) return;

        bool selected = ReferenceEquals(Selected, m) || ReferenceEquals(_fragmentStart, m);
        var stroke = selected ? SelectionBrush : Brushes.Black;
        double thickness = selected ? 2 : 1.2;
        double y = MessageY(index);
        bool dashed = m.Kind is MessageKind.Reply or MessageKind.Create;
        var label = UmlFormat.Message(m, index);

        if (m.SourceId == m.TargetId)
        {
            // Önmagának küldött üzenet: hurok jobbra
            double x1 = EdgeX(m.SourceId, y, true);
            double x2 = EdgeX(m.SourceId, y + SelfLoopDrop, true);
            double outer = src.CenterX + ActivationHalfWidth + SelfLoopWidth;
            var points = new PointCollection { new Point(x1, y), new Point(outer, y), new Point(outer, y + SelfLoopDrop), new Point(x2, y + SelfLoopDrop) };
            var loop = new Shapes.Polyline { Points = points, Stroke = stroke, StrokeThickness = thickness, Tag = m };
            if (dashed) loop.StrokeDashArray = new DoubleCollection { 6, 3 };
            AddShape(loop, 8);
            DrawArrowHead(m, new Point(x2, y + SelfLoopDrop), new Vector(-1, 0), stroke, thickness);
            AddLabel(m, label, new Point(outer + 6, y - 2), alignLeft: true);
            AddShape(new Shapes.Polyline { Points = points.Clone(), Stroke = Brushes.Transparent, StrokeThickness = 10, Tag = m, Cursor = Cursors.Hand }, 9);
            return;
        }

        bool toRight = tgt.CenterX >= src.CenterX;
        double startX = EdgeX(m.SourceId, y, toRight);
        double endX = m.Kind == MessageKind.Create
            ? tgt.CenterX + (toRight ? -tgt.HeaderWidth / 2 : tgt.HeaderWidth / 2)
            : EdgeX(m.TargetId, y, !toRight);

        var line = new Shapes.Line { X1 = startX, Y1 = y, X2 = endX, Y2 = y, Stroke = stroke, StrokeThickness = thickness, Tag = m };
        if (dashed) line.StrokeDashArray = new DoubleCollection { 6, 3 };
        AddShape(line, 8);
        DrawArrowHead(m, new Point(endX, y), new Vector(toRight ? 1 : -1, 0), stroke, thickness);
        AddLabel(m, label, new Point((startX + endX) / 2, y - 10), alignLeft: false);
        AddShape(new Shapes.Line { X1 = startX, Y1 = y, X2 = endX, Y2 = y, Stroke = Brushes.Transparent, StrokeThickness = 12, Tag = m, Cursor = Cursors.Hand }, 9);
    }

    private void DrawArrowHead(UmlMessage m, Point tip, Vector u, Brush stroke, double thickness)
    {
        var n = new Vector(-u.Y, u.X);
        var a = tip - u * 11 + n * 5;
        var b = tip - u * 11 - n * 5;
        if (m.Kind == MessageKind.Synchronous)
            AddShape(new Shapes.Polygon { Points = new PointCollection { tip, a, b }, Fill = stroke, Stroke = stroke, StrokeThickness = 1, Tag = m }, 8);
        else
            AddShape(new Shapes.Polyline { Points = new PointCollection { a, tip, b }, Stroke = stroke, StrokeThickness = thickness, Tag = m }, 8);
    }

    private void DrawFragment(UmlFragment f)
    {
        var range = Diagram.RangeOf(f);
        if (range == null) return;
        var (si, ei) = range.Value;

        // A beágyazási mélység szerint a belső keretek kicsit beljebb kerülnek.
        int depth = Diagram.Fragments.Count(g =>
        {
            if (ReferenceEquals(g, f)) return false;
            var r = Diagram.RangeOf(g);
            if (r == null) return false;
            var (gs, ge) = r.Value;
            bool contains = gs <= si && ge >= ei;
            bool strictly = gs < si || ge > ei || string.CompareOrdinal(g.Id, f.Id) < 0;
            return contains && strictly;
        });

        var involved = new HashSet<string>();
        bool lastIsSelf = false, anySelf = false;
        double selfRight = double.MinValue;
        for (int i = si; i <= ei; i++)
        {
            var m = Diagram.Messages[i];
            involved.Add(m.SourceId);
            involved.Add(m.TargetId);
            if (m.SourceId == m.TargetId && _layout.TryGetValue(m.SourceId, out var sl))
            {
                anySelf = true;
                selfRight = Math.Max(selfRight, sl.CenterX + SelfLoopWidth + 60);
                if (i == ei) lastIsSelf = true;
            }
        }
        var xs = involved.Where(_layout.ContainsKey).Select(id => _layout[id].CenterX).ToList();
        if (xs.Count == 0) return;

        double pad = Math.Max(30, 80 - depth * 12);
        double left = xs.Min() - pad;
        double right = xs.Max() + pad;
        if (anySelf) right = Math.Max(right, selfRight);
        double top = MessageY(si) - 30 + depth * 6;
        double bottom = MessageY(ei) + (lastIsSelf ? SelfLoopDrop : 0) + 16 - depth * 6;

        bool selected = ReferenceEquals(Selected, f);
        var stroke = selected ? SelectionBrush : FragmentStroke;

        var frame = new Shapes.Rectangle
        {
            Width = right - left,
            Height = bottom - top,
            Stroke = stroke,
            StrokeThickness = selected ? 2 : 1,
            Tag = f
        };
        SetLeft(frame, left);
        SetTop(frame, top);
        AddShape(frame, 0);

        var hit = new Shapes.Rectangle
        {
            Width = right - left,
            Height = bottom - top,
            Stroke = Brushes.Transparent,
            StrokeThickness = 8,
            Tag = f,
            Cursor = Cursors.Hand
        };
        SetLeft(hit, left);
        SetTop(hit, top);
        AddShape(hit, 0);

        // Kulcsszó „ötszögben” a bal felső sarokban
        var keyword = MakeText(UmlFormat.Keyword(f.Kind), 11, FontWeights.Bold, new Thickness(0));
        keyword.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double kw = keyword.DesiredSize.Width + 12, kh = keyword.DesiredSize.Height + 4;
        AddShape(new Shapes.Polygon
        {
            Points = new PointCollection
            {
                new Point(left, top), new Point(left + kw + 6, top), new Point(left + kw + 6, top + kh - 5),
                new Point(left + kw, top + kh), new Point(left, top + kh)
            },
            Fill = Brushes.White,
            Stroke = stroke,
            StrokeThickness = selected ? 2 : 1,
            Tag = f,
            Cursor = Cursors.Hand
        }, 1);
        keyword.Tag = f;
        SetLeft(keyword, left + 6);
        SetTop(keyword, top + 2);
        AddShape(keyword, 2);

        if (!string.IsNullOrWhiteSpace(f.Condition))
            AddFragmentText(f, $"[{f.Condition.Trim()}]", left + kw + 14, top + 3);

        // További régiók (operandusok): szaggatott elválasztó vonal és a régió feltétele
        foreach (var (startIndex, guard) in Diagram.RegionsOf(f).Skip(1))
        {
            double ey = MessageY(startIndex) - 26;
            AddShape(new Shapes.Line
            {
                X1 = left, Y1 = ey, X2 = right, Y2 = ey,
                Stroke = stroke, StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 6, 4 },
                Tag = f
            }, 0);
            var text = string.IsNullOrWhiteSpace(guard) ? (f.Kind == FragmentKind.Alt ? "else" : "") : guard.Trim();
            if (text.Length > 0) AddFragmentText(f, $"[{text}]", left + 8, ey + 2);
        }
    }

    private void AddFragmentText(UmlFragment f, string text, double x, double y)
    {
        var tb = MakeText(text, 11, FontWeights.Normal, new Thickness(0));
        tb.FontStyle = FontStyles.Italic;
        tb.Tag = f;
        SetLeft(tb, x);
        SetTop(tb, y);
        AddShape(tb, 2);
    }

    private void AddShape(UIElement shape, int z)
    {
        SetZIndex(shape, z);
        Children.Add(shape);
    }

    private void AddLabel(UmlMessage m, string text, Point anchor, bool alignLeft)
    {
        var tb = MakeText(text, 11, FontWeights.Normal, new Thickness(0));
        tb.Background = LabelBackground;
        tb.Padding = new Thickness(2, 0, 2, 0);
        tb.Tag = m;
        tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SetLeft(tb, alignLeft ? anchor.X : anchor.X - tb.DesiredSize.Width / 2);
        SetTop(tb, anchor.Y - tb.DesiredSize.Height / 2);
        AddShape(tb, 10);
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
            case SequenceEditorMode.AddLifeline:
                if (hit is not UmlLifeline) CreateLifelineAt(p);
                break;

            case SequenceEditorMode.AddMessage:
                if (hit is UmlLifeline lifeline) HandleMessageClick(lifeline, p.Y);
                else
                {
                    _messageSource = null;
                    Redraw();
                    StatusMessage?.Invoke("Kattints a KÜLDŐ életvonalra. (Esc: mégse)");
                }
                break;

            case SequenceEditorMode.AddFragment:
                if (hit is UmlMessage message) HandleFragmentClick(message);
                else StatusMessage?.Invoke("Üzenetre kattints (a nyílra vagy a feliratára). (Esc: mégse)");
                break;

            default:
                switch (hit)
                {
                    case UmlLifeline l when e.ClickCount == 2:
                        LifelineDoubleClicked?.Invoke(this, l);
                        break;
                    case UmlLifeline l:
                        Select(l);
                        _draggingLifeline = l;
                        _dragOffsetX = p.X - l.X;
                        CaptureMouse();
                        break;
                    case UmlMessage m:
                        Select(m);
                        _draggingMessage = m;
                        CaptureMouse();
                        break;
                    default:
                        Select(hit);
                        break;
                }
                break;
        }
        e.Handled = true;
    }

    private void CreateLifelineAt(Point p)
    {
        var lifeline = new UmlLifeline
        {
            Kind = _newLifelineKind,
            Name = Diagram.CreateUniqueLifelineName(_newLifelineKind == LifelineKind.Actor ? "Aktor" : "objektum"),
            X = Math.Max(60, Snap(p.X))
        };
        Diagram.Lifelines.Add(lifeline);
        FinishCreation();
        Select(lifeline);
        StatusMessage?.Invoke($"„{lifeline.Name}” életvonal létrehozva. A jobb oldalon megadhatod az osztályát.");
    }

    private void HandleMessageClick(UmlLifeline clicked, double y)
    {
        if (_messageSource == null)
        {
            _messageSource = clicked;
            _messageSourceY = y;
            Redraw();
            StatusMessage?.Invoke($"Küldő: {UmlFormat.Lifeline(clicked, _model)}. Most kattints a CÍMZETT életvonalra (ugyanarra is lehet).");
            return;
        }

        var source = _messageSource;
        bool self = ReferenceEquals(source, clicked);
        if (self && _newMessageKind is not (MessageKind.Synchronous or MessageKind.Asynchronous))
        {
            StatusMessage?.Invoke("Önmagának csak szinkron vagy aszinkron üzenetet küldhet egy életvonal.");
            return;
        }

        // Beszúrás oda, ahová a küldőre kattintottunk
        int insertAt = 0;
        while (insertAt < Diagram.Messages.Count && MessageY(insertAt) < _messageSourceY) insertAt++;

        var message = new UmlMessage
        {
            SourceId = source.Id,
            TargetId = clicked.Id,
            Kind = _newMessageKind,
            Name = _newMessageKind switch
            {
                MessageKind.Reply => "",
                MessageKind.Create => "",
                MessageKind.Destroy => "",
                _ => "uzenet"
            }
        };
        Diagram.Messages.Insert(insertAt, message);
        FinishCreation();
        Select(message);
        StatusMessage?.Invoke($"{UmlFormat.KindName(message.Kind)} létrehozva. A nevét a jobb oldali panelen adhatod meg.");
    }

    private void HandleFragmentClick(UmlMessage clicked)
    {
        if (_fragmentStart == null)
        {
            _fragmentStart = clicked;
            Redraw();
            StatusMessage?.Invoke("Most kattints az UTOLSÓ üzenetre, amelyet a keret tartalmaz (ugyanarra is lehet).");
            return;
        }

        var first = _fragmentStart;
        bool ordered = Diagram.IndexOf(first.Id) <= Diagram.IndexOf(clicked.Id);
        var fragment = new UmlFragment
        {
            Kind = _newFragmentKind,
            StartMessageId = ordered ? first.Id : clicked.Id,
            EndMessageId = ordered ? clicked.Id : first.Id,
            Condition = _newFragmentKind switch
            {
                FragmentKind.Loop => "minden elemre",
                FragmentKind.Par or FragmentKind.Critical => "",
                _ => "feltétel"
            }
        };
        Diagram.Fragments.Add(fragment);
        FinishCreation();
        Select(fragment);
        StatusMessage?.Invoke($"{UmlFormat.Keyword(fragment.Kind)} fragmens létrehozva. A feltételt a jobb oldalon adhatod meg.");
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);

        if (e.LeftButton == MouseButtonState.Pressed && _draggingLifeline != null)
        {
            double x = Math.Max(60, Snap(p.X - _dragOffsetX));
            if (x != _draggingLifeline.X) _draggingLifeline.X = x;
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed && _draggingMessage != null)
        {
            // Üzenet függőleges húzása: átrendezés
            int current = Diagram.IndexOf(_draggingMessage.Id);
            int target = (int)Math.Round((p.Y - FirstMessageY) / RowHeight);
            target = Math.Clamp(target, 0, Diagram.Messages.Count - 1);
            if (current >= 0 && target != current) Diagram.Messages.Move(current, target);
            return;
        }

        if (_mode == SequenceEditorMode.AddMessage && _messageSource != null &&
            _layout.TryGetValue(_messageSource.Id, out var lay))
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
            _rubberBand.X1 = lay.CenterX;
            _rubberBand.Y1 = _messageSourceY;
            _rubberBand.X2 = p.X;
            _rubberBand.Y2 = _messageSourceY;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_draggingLifeline != null || _draggingMessage != null)
        {
            _draggingLifeline = null;
            _draggingMessage = null;
            ReleaseMouseCapture();
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _draggingLifeline = null;
        _draggingMessage = null;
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
            if (d is FrameworkElement { Tag: UmlLifeline or UmlMessage or UmlFragment } fe)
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
            double w = Math.Max(200, _layout.Values.Select(v => v.CenterX + Math.Max(v.HeaderWidth / 2, 150)).DefaultIfEmpty(0).Max() + 40);
            double h = MessageY(Math.Max(Diagram.Messages.Count, 1)) + 50;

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
