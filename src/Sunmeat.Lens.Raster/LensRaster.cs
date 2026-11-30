using System.Text;
using SkiaSharp;
using Svg.Skia;

namespace Sunmeat.Lens.Raster;

/// <summary>Settings for resolution and JPEG compression.</summary>
public sealed record LensRasterOptions
{
    /// <summary>Pixel scale relative to the vector diagram, from 0.25× to 8×. The default is 3×.</summary>
    public double Scale { get; init; } = 3;

    /// <summary>JPEG quality between 1 and 100. The default is 96.</summary>
    public int JpegQuality { get; init; } = 96;
}

/// <summary>Exports the same vector class or object diagram as lossless PNG or high-quality JPEG.</summary>
public static class LensRaster
{
    private const long MaxPixels = 64_000_000;
    private const int MaxSide = 16_384;

    /// <summary>Writes lossless PNG at the selected resolution.</summary>
    public static void SavePng(this LensDiagram diagram, string path, LensRasterOptions? options = null) =>
        Save(diagram, path, SKEncodedImageFormat.Png, options ?? new());

    /// <summary>Writes JPEG at the selected resolution and quality.</summary>
    public static void SaveJpeg(this LensDiagram diagram, string path, LensRasterOptions? options = null) =>
        Save(diagram, path, SKEncodedImageFormat.Jpeg, options ?? new());

    /// <summary>Writes PNG or JPEG according to the file extension.</summary>
    public static void SaveRaster(this LensDiagram diagram, string path, LensRasterOptions? options = null)
    {
        var format = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => SKEncodedImageFormat.Png,
            ".jpeg" or ".jpg" => SKEncodedImageFormat.Jpeg,
            _ => throw new ArgumentException("The raster output extension must be .png, .jpg, or .jpeg.", nameof(path))
        };
        Save(diagram, path, format, options ?? new());
    }

    private static void Save(LensDiagram diagram, string path, SKEncodedImageFormat format, LensRasterOptions options)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!(options.Scale >= 0.25 && options.Scale <= 8)) throw new ArgumentOutOfRangeException(nameof(options), "Scale must be between 0.25 and 8.");
        if (options.JpegQuality is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(options), "JPEG quality must be between 1 and 100.");

        using var svg = new SKSvg();
        svg.Settings.EnableJavaScript = false;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(diagram.ToSvg()), writable: false);
        var picture = svg.Load(input) ?? throw new InvalidOperationException("The vector diagram could not be loaded.");
        var bounds = picture.CullRect;
        var width = Math.Ceiling(bounds.Width * options.Scale);
        var height = Math.Ceiling(bounds.Height * options.Scale);
        if (!(width is > 0 and <= MaxSide && height is > 0 and <= MaxSide && width * height <= MaxPixels))
            throw new InvalidOperationException("The raster exceeds the 16,384-pixel side or 64-megapixel area limit. Use a smaller scale or fewer nodes.");

        using var surface = SKSurface.Create(new SKImageInfo((int)width, (int)height, SKColorType.Rgba8888, SKAlphaType.Premul))
            ?? throw new InvalidOperationException("The raster surface could not be allocated.");
        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.Scale((float)options.Scale);
        surface.Canvas.Translate(-bounds.Left, -bounds.Top);
        surface.Canvas.DrawPicture(picture);
        using var image = surface.Snapshot();
        using var data = image.Encode(format, format == SKEncodedImageFormat.Png ? 100 : options.JpegQuality)
            ?? throw new InvalidOperationException("The raster could not be encoded.");
        using var output = File.Create(path);
        data.SaveTo(output);
    }
}
