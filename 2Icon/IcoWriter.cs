using System.Buffers.Binary;
using SkiaSharp;

namespace TwoIcon;

/// <summary>Формат хранения кадра внутри <c>.ico</c>.</summary>
internal enum FrameFormat
{
    /// <summary>Несжатый 32-битный DIB (BITMAPINFOHEADER + XOR-битмап + AND-маска).</summary>
    Bmp,

    /// <summary>Кадр в формате PNG, поддерживается Windows Vista и новее.</summary>
    Png,
}

/// <summary>Один кадр иконки: размеры, формат и закодированные данные.</summary>
/// <param name="Width">Ширина кадра в пикселях.</param>
/// <param name="Height">Высота кадра в пикселях.</param>
/// <param name="Format">Формат закодированных данных.</param>
/// <param name="Data">Закодированные данные кадра.</param>
internal sealed record IcoFrame(int Width, int Height, FrameFormat Format, byte[] Data);

/// <summary>Собирает двоичную структуру контейнера Windows <c>.ico</c>.</summary>
internal static class IcoWriter
{
    private const int HeaderSize = 6;
    private const int EntrySize = 16;

    /// <summary>Собирает файл иконки из готовых кадров.</summary>
    /// <param name="frames">Кадры в порядке записи.</param>
    /// <exception cref="ArgumentException">Кадров нет или их больше 255.</exception>
    public static byte[] Build(IReadOnlyList<IcoFrame> frames)
    {
        if (frames.Count == 0)
            throw new ArgumentException("At least one frame is required.", nameof(frames));
        if (frames.Count > byte.MaxValue)
            throw new ArgumentException("An .ico file cannot hold more than 255 frames.", nameof(frames));

        var total = HeaderSize + EntrySize * frames.Count + frames.Sum(f => f.Data.Length);
        var buffer = new byte[total];
        var span = buffer.AsSpan();

        BinaryPrimitives.WriteUInt16LittleEndian(span, 0);                 // зарезервировано
        BinaryPrimitives.WriteUInt16LittleEndian(span[2..], 1);            // 1 = иконка
        BinaryPrimitives.WriteUInt16LittleEndian(span[4..], (ushort)frames.Count);

        var offset = HeaderSize + EntrySize * frames.Count;
        for (var i = 0; i < frames.Count; i++)
        {
            var frame = frames[i];
            var entry = span.Slice(HeaderSize + EntrySize * i, EntrySize);

            entry[0] = frame.Width >= 256 ? (byte)0 : (byte)frame.Width;
            entry[1] = frame.Height >= 256 ? (byte)0 : (byte)frame.Height;
            entry[2] = 0;                                                  // размер палитры
            entry[3] = 0;                                                  // зарезервировано
            BinaryPrimitives.WriteUInt16LittleEndian(entry[4..], 1);        // цветовые плоскости
            BinaryPrimitives.WriteUInt16LittleEndian(entry[6..], 32);       // бит на пиксель
            BinaryPrimitives.WriteInt32LittleEndian(entry[8..], frame.Data.Length);
            BinaryPrimitives.WriteInt32LittleEndian(entry[12..], offset);

            offset += frame.Data.Length;
        }

        var payload = span[(HeaderSize + EntrySize * frames.Count)..];
        foreach (var frame in frames)
        {
            frame.Data.CopyTo(payload);
            payload = payload[frame.Data.Length..];
        }

        return buffer;
    }

    /// <summary>Кодирует кадр как PNG.</summary>
    /// <exception cref="InvalidOperationException">Кодирование не удалось.</exception>
    public static byte[] EncodePng(SKBitmap bitmap)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidOperationException("Failed to encode the frame as PNG.");

        return data.ToArray();
    }

    /// <summary>
    /// Кодирует 32-битный DIB-кадр с обратным порядком строк. Высота в заголовке удваивается,
    /// потому что формат хранит цветовой битмап и 1-битную AND-маску одним блоком.
    /// </summary>
    public static byte[] EncodeDib(SKBitmap bitmap)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var xorStride = width * 4;
        var maskStride = (width + 31) / 32 * 4;
        var xorSize = xorStride * height;
        var maskSize = maskStride * height;

        var buffer = new byte[40 + xorSize + maskSize];
        var header = buffer.AsSpan(0, 40);

        BinaryPrimitives.WriteInt32LittleEndian(header, 40);              // biSize
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], width);      // biWidth
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], height * 2); // biHeight (XOR + AND)
        BinaryPrimitives.WriteInt16LittleEndian(header[12..], 1);         // biPlanes
        BinaryPrimitives.WriteInt16LittleEndian(header[14..], 32);        // biBitCount
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 0);         // BI_RGB
        BinaryPrimitives.WriteInt32LittleEndian(header[20..], xorSize + maskSize);

        var pixels = bitmap.Pixels; // RGBA, сверху вниз, без предумножения альфы
        var maskOffset = 40 + xorSize;

        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width;
            var xorRow = 40 + y * xorStride;
            var maskRow = maskOffset + y * maskStride;

            for (var x = 0; x < width; x++)
            {
                var color = pixels[sourceRow + x];
                var p = xorRow + x * 4;
                buffer[p] = color.Blue;
                buffer[p + 1] = color.Green;
                buffer[p + 2] = color.Red;
                buffer[p + 3] = color.Alpha;

                if (color.Alpha == 0)
                    buffer[maskRow + (x >> 3)] |= (byte)(0x80 >> (x & 7));
            }
        }

        return buffer;
    }
}
