using System.Xml.Linq;
using SkiaSharp;

namespace Melange.Controls.Export;

/// <summary>Writes pictures as PNG, SVG or PDF.</summary>
public static class PictureFile
{
    /// <summary>The pixels of a PNG per unit of the picture, unless it would be too large.</summary>
    private const double PngScale = 2;
    private const double MaxPngPixels = 64e6;
    private const double MaxPngSide = 16_000;

    /// <summary>PDF points per pixel: a point is 1/72 inch, a pixel 1/96.</summary>
    private const float PointsPerPixel = 0.75f;

    // A4 in points.
    private const float PaperShort = 595.28f;
    private const float PaperLong = 841.89f;
    private const float PaperMargin = 36;
    private const float TitleHeight = 20;

    public static void WritePng(Stream output, Picture picture)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(picture);
        var (width, height) = (picture.Size.Width, picture.Size.Height);
        var scale = Math.Min(PngScale, Math.Min(MaxPngSide / Math.Max(width, height), Math.Sqrt(MaxPngPixels / (width * height))));
        var info = new SKImageInfo(Math.Max(1, (int)Math.Ceiling(width * scale)), Math.Max(1, (int)Math.Ceiling(height * scale)), SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info) ?? throw new IOException("There is not enough memory for the picture.");
        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.Scale((float)scale);
        picture.Paint(surface.Canvas);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        data.SaveTo(output);
    }

    public static void WriteSvg(Stream output, Picture picture)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(picture);
        using var svg = new MemoryStream();
        var size = SKRect.Create((float)picture.Size.Width, (float)picture.Size.Height);
        using (var canvas = SKSvgCanvas.Create(size, svg))
        {
            picture.Paint(canvas);
        }

        // Skia writes only a width and height, with which a picture cannot be scaled in a page.
        svg.Position = 0;
        var document = XDocument.Load(svg);
        document.Root!.SetAttributeValue("viewBox", FormattableString.Invariant($"0 0 {size.Width} {size.Height}"));
        document.Root.AddFirst(new XElement(document.Root.Name.Namespace + "title", picture.Title));
        document.Save(output);
    }

    /// <summary>One page of the picture's own size.</summary>
    public static void WritePdf(Stream output, Picture picture)
    {
        ArgumentNullException.ThrowIfNull(picture);
        WritePdf(output, picture.Title, [picture], (document, p) =>
        {
            using var canvas = document.BeginPage((float)p.Size.Width * PointsPerPixel, (float)p.Size.Height * PointsPerPixel);
            canvas.Scale(PointsPerPixel);
            p.Paint(canvas);
            document.EndPage();
        });
    }

    /// <summary>
    /// Pages to print: every picture on an A4 page of its own, upright or on its side, with its title below it. Large ones
    /// are made to fit, small ones are not enlarged.
    /// </summary>
    public static void WritePdfPages(Stream output, string title, IReadOnlyList<Picture> pictures) =>
        WritePdf(output, title, pictures, (document, picture) =>
        {
            var upright = picture.Size.Height > picture.Size.Width;
            var (width, height) = upright ? (PaperShort, PaperLong) : (PaperLong, PaperShort);
            var room = new SKRect(PaperMargin, PaperMargin, width - PaperMargin, height - PaperMargin - TitleHeight);
            using var canvas = document.BeginPage(width, height);

            var scale = Math.Min(PointsPerPixel, Math.Min(room.Width / (float)picture.Size.Width, room.Height / (float)picture.Size.Height));
            canvas.Save();
            canvas.Translate(room.MidX - ((float)picture.Size.Width * scale / 2), room.MidY - ((float)picture.Size.Height * scale / 2));
            canvas.Scale(scale);
            canvas.ClipRect(SKRect.Create((float)picture.Size.Width, (float)picture.Size.Height));
            picture.Paint(canvas);
            canvas.Restore();

            using var font = new SKFont { Size = 9 };
            using var paint = new SKPaint { Color = new SKColor(0x6B, 0x62, 0x5A), IsAntialias = true };
            canvas.DrawText(picture.Title, room.Left, height - PaperMargin, SKTextAlign.Left, font, paint);
            document.EndPage();
        });

    private static void WritePdf(Stream output, string title, IReadOnlyList<Picture> pictures, Action<SKDocument, Picture> page)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(pictures);
        using var document = SKDocument.CreatePdf(output, new SKDocumentPdfMetadata { Title = title, Creator = "Melange", Creation = DateTime.Now, RasterDpi = 300 });
        foreach (var picture in pictures)
        {
            page(document, picture);
        }

        document.Close();
    }
}
