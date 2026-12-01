using Svg.Skia;
using SkiaSharp;

namespace TwoIcon;

internal enum FitMode
{
    Contain,
    Cover,
    Stretch,
}

/// <summary>Loads a source image and renders square icon frames from it.</summary>
internal abstract class IconSource : IDisposable
{
    /// <summary>Width / height of the source artwork.</summary>
    public abstract float AspectRatio { get; }

    /// <summary>Draws the source centred in <paramref name="destination"/>.</summary>
    public abstract void Draw(SKCanvas canvas, SKRect destination, SKSamplingOptions sampling);

    public abstract void Dispose();

    public static IconSource Load(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();

        if (extension == ".svg")
        {
            using var stream = File.OpenRead(path);
            return SvgIconSource.Load(stream);
        }

        if (extension is ".png" or ".bmp" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".ico")
        {
            using var stream = File.OpenRead(path);
            return BitmapIconSource.Load(stream);
        }

        throw new NotSupportedException($"Unsupported input format '{extension}'.");
    }
}

internal sealed class BitmapIconSource(SKBitmap bitmap) : IconSource
{
    private static readonly SKSamplingOptions ResampleQuality = new(SKCubicResampler.Mitchell);

    private readonly SKBitmap _bitmap = bitmap;

    public override float AspectRatio => (float)_bitmap.Width / _bitmap.Height;

    public static BitmapIconSource Load(Stream stream)
    {
        var bitmap = SKBitmap.Decode(stream)
            ?? throw new InvalidDataException("The file is not a readable raster image.");

        // Skia composites and filters in premultiplied alpha, so normalise unusual sources once.
        if (bitmap.AlphaType is SKAlphaType.Unpremul)
        {
            var normalized = ToPremultiplied(bitmap);
            bitmap.Dispose();
            bitmap = normalized;
        }

        if (!bitmap.IsImmutable)
            bitmap.SetImmutable();

        return new BitmapIconSource(bitmap);
    }

    private static SKBitmap ToPremultiplied(SKBitmap source)
    {
        var target = new SKBitmap(new SKImageInfo(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(target);
        using var image = SKImage.FromBitmap(source);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
        return target;
    }

    public override void Draw(SKCanvas canvas, SKRect destination, SKSamplingOptions sampling)
    {
        using var prepared = Downscale((int)Math.Round(destination.Width), (int)Math.Round(destination.Height));
        using var image = SKImage.FromBitmap(prepared ?? _bitmap);
        canvas.DrawImage(image, destination, sampling);
    }

    /// <summary>
    /// Halves the bitmap until it is at most twice the target size. A single huge reduction
    /// samples far fewer source pixels than the result has, which produces aliasing; the
    /// repeated halving keeps every intermediate step well sampled.
    /// </summary>
    private SKBitmap? Downscale(int targetWidth, int targetHeight)
    {
        if (targetWidth < 1 || targetHeight < 1)
            return null;

        if (_bitmap.Width <= targetWidth * 2 && _bitmap.Height <= targetHeight * 2)
            return null;

        var current = _bitmap;
        SKBitmap? owned = null;

        while (current.Width > targetWidth * 2 && current.Height > targetHeight * 2)
        {
            var info = new SKImageInfo(
                Math.Max(targetWidth, current.Width / 2),
                Math.Max(targetHeight, current.Height / 2),
                _bitmap.ColorType,
                _bitmap.AlphaType);

            var next = current.Resize(info, ResampleQuality);
            if (next is null)
                break;

            owned?.Dispose();
            owned = next;
            current = next;
        }

        return owned;
    }

    public override void Dispose() => _bitmap.Dispose();
}

internal sealed class SvgIconSource(SKSvg svg, SKRect bounds) : IconSource
{
    private readonly SKSvg _svg = svg;
    private readonly SKRect _bounds = bounds;

    public override float AspectRatio => _bounds.Width / _bounds.Height;

    public static SvgIconSource Load(Stream stream)
    {
        var svg = new SKSvg();
        SKPicture? picture;
        try
        {
            picture = svg.Load(stream);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            svg.Dispose();
            throw new InvalidDataException($"The file is not a readable SVG document: {ex.Message}", ex);
        }

        var bounds = picture?.CullRect ?? SKRect.Empty;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            svg.Dispose();
            throw new InvalidDataException(
                "The SVG has no usable size; add a width/height or a viewBox attribute.");
        }

        return new SvgIconSource(svg, bounds);
    }

    public override void Draw(SKCanvas canvas, SKRect destination, SKSamplingOptions sampling)
    {
        var picture = _svg.Picture;
        if (picture is null)
            return;

        var scale = destination.Width / _bounds.Width;
        canvas.Save();
        canvas.Translate(destination.Left, destination.Top);
        canvas.Scale(scale);
        canvas.Translate(-_bounds.Left, -_bounds.Top);
        canvas.DrawPicture(picture);
        canvas.Restore();
    }

    public override void Dispose() => _svg.Dispose();
}

/// <summary>Turns a source image into square icon frames at the requested sizes.</summary>
internal static class IconRenderer
{
    public static SKBitmap Render(IconSource source, int size, FitMode fit, float padding, SKColor background)
    {
        var info = new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul);
        var bitmap = new SKBitmap(info);
        bitmap.Erase(SKColors.Transparent);

        using var canvas = new SKCanvas(bitmap);
        if (background.Alpha > 0)
            canvas.Clear(background);

        var inset = size * Math.Clamp(padding, 0f, 0.45f);
        var box = SKRect.Create(inset, inset, size - 2 * inset, size - 2 * inset);
        var destination = Place(source.AspectRatio, box, fit);

        canvas.Save();
        canvas.ClipRect(new SKRect(0, 0, size, size), antialias: true);
        source.Draw(canvas, destination, new SKSamplingOptions(SKCubicResampler.Mitchell));
        canvas.Restore();
        canvas.Flush();

        return bitmap;
    }

    private static SKRect Place(float aspectRatio, SKRect box, FitMode fit)
    {
        if (fit == FitMode.Stretch)
            return box;

        var boxRatio = box.Width / box.Height;
        var widerThanBox = aspectRatio > boxRatio;
        float width, height;

        if (widerThanBox == (fit == FitMode.Contain))
        {
            // Constrain by width: "contain" on a wide source, or "cover" on a tall one.
            width = box.Width;
            height = width / aspectRatio;
        }
        else
        {
            height = box.Height;
            width = height * aspectRatio;
        }

        return SKRect.Create(
            box.MidX - width / 2f,
            box.MidY - height / 2f,
            width,
            height);
    }
}
