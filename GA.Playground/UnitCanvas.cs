using Avalonia;
using Avalonia.Controls;

namespace GA.Playground;

/// <summary>Draws in a square of 1 x 1 units, as large as fits, and reports the pointer in those units.</summary>
public abstract class UnitCanvas : Control
{
    protected Rect Square
    {
        get
        {
            double size = Math.Min(Bounds.Width, Bounds.Height);
            return new Rect((Bounds.Width - size) / 2, (Bounds.Height - size) / 2, size, size);
        }
    }

    protected Point ToScreen(double x, double y) => new(Square.X + x * Square.Width, Square.Y + y * Square.Height);

    protected Point ToUnit(Point p) => new(
        Math.Clamp((p.X - Square.X) / Math.Max(1, Square.Width), 0, 1),
        Math.Clamp((p.Y - Square.Y) / Math.Max(1, Square.Height), 0, 1));
}
