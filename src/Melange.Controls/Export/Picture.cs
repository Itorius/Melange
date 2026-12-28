using Avalonia;
using SkiaSharp;

namespace Melange.Controls.Export;

/// <summary>A schematic or plot to put in a file: its size in pixels at 100 %, and how it is painted from the origin on.</summary>
/// <remarks>Everything it shows is fixed when it is made, so it can be painted on any thread.</remarks>
public sealed class Picture
{
    private readonly Action<SKCanvas> _paint;

    internal Picture(string title, Size size, Action<SKCanvas> paint)
    {
        Title = title;
        Size = size;
        _paint = paint;
    }

    public string Title { get; }

    public Size Size { get; }

    internal void Paint(SKCanvas canvas) => _paint(canvas);
}
