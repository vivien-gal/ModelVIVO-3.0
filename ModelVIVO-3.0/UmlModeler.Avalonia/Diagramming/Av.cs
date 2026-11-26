using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.VisualTree;

namespace UmlModeler.Diagramming;

/// <summary>
/// Kis segédfüggvények az Avalonia-s rajzolóhoz. A WPF-es változat ugyanezt a WPF beépített
/// eszközeivel csinálja; itt egy helyen gyűjtöttük össze, ami Avaloniában másképp megy.
/// </summary>
internal static class Av
{
    private static Cursor? _cross, _hand, _sizeAll, _sizeNs, _sizeWe, _sizeNwse;

    public static Cursor Cross => _cross ??= new Cursor(StandardCursorType.Cross);
    public static Cursor Hand => _hand ??= new Cursor(StandardCursorType.Hand);
    public static Cursor SizeAll => _sizeAll ??= new Cursor(StandardCursorType.SizeAll);
    public static Cursor SizeNS => _sizeNs ??= new Cursor(StandardCursorType.SizeNorthSouth);
    public static Cursor SizeWE => _sizeWe ??= new Cursor(StandardCursorType.SizeWestEast);
    public static Cursor SizeNWSE => _sizeNwse ??= new Cursor(StandardCursorType.BottomRightCorner);

    public static readonly IBrush GridLineBrush = new ImmutableSolidColorBrush(Color.FromRgb(236, 236, 236));
    private static readonly IPen GridPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(236, 236, 236)), 1);

    public static IBrush Rgb(byte r, byte g, byte b) => new ImmutableSolidColorBrush(Color.FromRgb(r, g, b));
    public static IBrush Argb(byte a, byte r, byte g, byte b) => new ImmutableSolidColorBrush(Color.FromArgb(a, r, g, b));

    public static AvaloniaList<double> Dash(params double[] values) => new(values);

    /// <summary>Két pont különbsége vektorként (Avaloniában a Point − Point eredménye Point).</summary>
    public static Vector Sub(Point a, Point b) => new(a.X - b.X, a.Y - b.Y);

    public static double Dist(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    public static Vector Unit(Vector v)
    {
        double len = Math.Sqrt(v.X * v.X + v.Y * v.Y);
        return len < 0.001 ? new Vector(1, 0) : new Vector(v.X / len, v.Y / len);
    }

    public static Point Add(Point p, Vector v, double k = 1) => new(p.X + v.X * k, p.Y + v.Y * k);

    public static void Z(Control c, int z) => c.ZIndex = z;

    public static Rect Union(Rect a, Rect b)
    {
        double x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
        double r = Math.Max(a.X + a.Width, b.X + b.Width), bo = Math.Max(a.Y + a.Height, b.Y + b.Height);
        return new Rect(x, y, r - x, bo - y);
    }

    public static Rect Union(Rect a, Point p) => Union(a, new Rect(p.X, p.Y, 0, 0));

    public static bool IsEmpty(Rect r) => r.Width <= 0 && r.Height <= 0;

    public static Rect Inflate(Rect r, double dx, double dy) =>
        new(r.X - dx, r.Y - dy, Math.Max(0, r.Width + 2 * dx), Math.Max(0, r.Height + 2 * dy));

    public static bool Intersects(Rect a, Rect b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

    public static Size Measure(Control c)
    {
        c.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return c.DesiredSize;
    }

    /// <summary>Halvány négyzetrács a diagram hátterén (20 képpontonként).</summary>
    public static void DrawGrid(DrawingContext ctx, Size size)
    {
        for (double x = 0; x <= size.Width; x += 20)
            ctx.DrawLine(GridPen, new Point(x + 0.5, 0), new Point(x + 0.5, size.Height));
        for (double y = 0; y <= size.Height; y += 20)
            ctx.DrawLine(GridPen, new Point(0, y + 0.5), new Point(size.Width, y + 0.5));
    }

    /// <summary>
    /// A kattintott vizuális elemtől felfelé haladva megkeresi az első olyan elemet, amelynek
    /// Tag-je modellelem (a <paramref name="accept"/> szerint).
    /// </summary>
    public static object? FindTag(object? source, Visual stop, Func<object, bool> accept)
    {
        var v = source as Visual;
        while (v != null && !ReferenceEquals(v, stop))
        {
            if (v is Control c && c.Tag != null && accept(c.Tag)) return c.Tag;
            v = v.GetVisualParent();
        }
        return null;
    }

    /// <summary>A vezérlő bal felső (w × h) részének mentése PNG képbe.</summary>
    public static void SavePng(Control control, double w, double h, string path)
    {
        control.UpdateLayout();
        var size = new PixelSize((int)Math.Ceiling(Math.Max(1, w)), (int)Math.Ceiling(Math.Max(1, h)));
        using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        bitmap.Render(control);
        bitmap.Save(path);
    }
}
