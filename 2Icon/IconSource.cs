using Svg.Skia;
using SkiaSharp;

namespace TwoIcon;

/// <summary>Способ вписывания изображения в квадратный кадр.</summary>
internal enum FitMode
{
    /// <summary>Вписать целиком, сохраняя пропорции (поле остаётся пустым).</summary>
    Contain,

    /// <summary>Заполнить кадр, сохраняя пропорции (края обрезаются).</summary>
    Cover,

    /// <summary>Растянуть на весь кадр, не сохраняя пропорции.</summary>
    Stretch,
}

/// <summary>Загружает исходное изображение и рисует из него квадратные кадры иконки.</summary>
internal abstract class IconSource : IDisposable
{
    /// <summary>Отношение ширины исходного изображения к его высоте.</summary>
    public abstract float AspectRatio { get; }

    /// <summary>Рисует изображение по центру области <paramref name="destination"/>.</summary>
    /// <param name="canvas">Канва, на которую выполняется рисование.</param>
    /// <param name="destination">Прямоугольник, в который вписывается изображение.</param>
    /// <param name="sampling">Настройки интерполяции при масштабировании.</param>
    public abstract void Draw(SKCanvas canvas, SKRect destination, SKSamplingOptions sampling);

    /// <summary>Освобождает ресурсы исходного изображения.</summary>
    public abstract void Dispose();

    /// <summary>Загружает изображение по пути, выбирая реализацию по расширению файла.</summary>
    /// <exception cref="NotSupportedException">Расширение файла не поддерживается.</exception>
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

/// <summary>Растровое изображение (PNG, BMP, JPEG, GIF, WebP, ICO), декодированное в SkiaSharp.</summary>
internal sealed class BitmapIconSource(SKBitmap bitmap) : IconSource
{
    private static readonly SKSamplingOptions ResampleQuality = new(SKCubicResampler.Mitchell);

    private readonly SKBitmap _bitmap = bitmap;

    /// <inheritdoc />
    public override float AspectRatio => (float)_bitmap.Width / _bitmap.Height;

    /// <summary>Декодирует растровое изображение из потока.</summary>
    /// <exception cref="InvalidDataException">Данные не являются читаемым растровым изображением.</exception>
    public static BitmapIconSource Load(Stream stream)
    {
        var bitmap = SKBitmap.Decode(stream)
            ?? throw new InvalidDataException("The file is not a readable raster image.");

        // Skia работает с предумноженной альфой, поэтому необычные источники приводим к ней сразу.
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

    /// <summary>Перерисовывает изображение с предумноженной альфой.</summary>
    private static SKBitmap ToPremultiplied(SKBitmap source)
    {
        var target = new SKBitmap(new SKImageInfo(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(target);
        using var image = SKImage.FromBitmap(source);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
        return target;
    }

    /// <inheritdoc />
    public override void Draw(SKCanvas canvas, SKRect destination, SKSamplingOptions sampling)
    {
        using var prepared = Downscale((int)Math.Round(destination.Width), (int)Math.Round(destination.Height));
        using var image = SKImage.FromBitmap(prepared ?? _bitmap);
        canvas.DrawImage(image, destination, sampling);
    }

    /// <summary>
    /// Уменьшает изображение вдвое, пока оно не станет не более чем вдвое больше целевого размера.
    /// Одно резкое уменьшение опрашивает меньше пикселей источника, чем есть в результате, и даёт
    /// ступенчатые края; последовательное деление пополам сохраняет достаточную выборку на каждом шаге.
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

    /// <summary>Освобождает декодированное растровое изображение.</summary>
    public override void Dispose() => _bitmap.Dispose();
}

/// <summary>SVG-документ, который растрируется заново для каждого размера кадра.</summary>
internal sealed class SvgIconSource(SKSvg svg, SKRect bounds) : IconSource
{
    private readonly SKSvg _svg = svg;
    private readonly SKRect _bounds = bounds;

    /// <inheritdoc />
    public override float AspectRatio => _bounds.Width / _bounds.Height;

    /// <summary>Загружает SVG-документ из потока.</summary>
    /// <exception cref="InvalidDataException">Документ не читается или не имеет размеров.</exception>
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

    /// <inheritdoc />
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

    /// <summary>Освобождает загруженный SVG-документ.</summary>
    public override void Dispose() => _svg.Dispose();
}

/// <summary>Преобразует исходное изображение в квадратные кадры иконки нужных размеров.</summary>
internal static class IconRenderer
{
    /// <summary>Рисует один квадратный кадр заданного размера.</summary>
    /// <param name="source">Исходное изображение.</param>
    /// <param name="size">Сторона кадра в пикселях.</param>
    /// <param name="fit">Способ вписывания изображения в кадр.</param>
    /// <param name="padding">Отступ вокруг изображения как доля стороны кадра.</param>
    /// <param name="background">Цвет заливки; прозрачный цвет оставляет фон пустым.</param>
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

    /// <summary>Вычисляет прямоугольник, в который вписывается изображение с учётом режима и пропорций.</summary>
    private static SKRect Place(float aspectRatio, SKRect box, FitMode fit)
    {
        if (fit == FitMode.Stretch)
            return box;

        var boxRatio = box.Width / box.Height;
        var widerThanBox = aspectRatio > boxRatio;
        float width, height;

        if (widerThanBox == (fit == FitMode.Contain))
        {
            // Ограничиваем по ширине: "contain" для широкого источника или "cover" для высокого.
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
