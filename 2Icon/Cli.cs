using System.Globalization;
using System.Text;
using SkiaSharp;

namespace TwoIcon;

/// <summary>Параметры командной строки, разобранные из аргументов процесса.</summary>
internal sealed class CliOptions
{
    /// <summary>Входные файлы, которые нужно преобразовать.</summary>
    public List<string> Inputs { get; } = [];

    /// <summary>Выходной файл или существующий каталог; <see langword="null"/> — писать рядом с входными файлами.</summary>
    public string? Output { get; set; }

    /// <summary>Размеры кадров в пикселях.</summary>
    public int[] Sizes { get; set; } = [16, 24, 32, 48, 64, 128, 256];

    /// <summary>Цвет заливки под изображением.</summary>
    public SKColor Background { get; set; } = SKColors.Transparent;

    /// <summary>Отступ вокруг изображения как доля размера кадра (0..0.45).</summary>
    public float Padding { get; set; }

    /// <summary>Способ вписывания изображения в квадратный кадр.</summary>
    public FitMode Fit { get; set; } = FitMode.Contain;

    /// <summary>Принудительный формат кадров; <see langword="null"/> — DIB до 256 px, PNG для 256 px.</summary>
    public FrameFormat? ForcedFormat { get; set; }

    /// <summary>Выводить дополнительную информацию о ходе обработки.</summary>
    public bool Verbose { get; set; }
}

/// <summary>Разбор аргументов командной строки и запуск преобразования.</summary>
internal static class Cli
{
    private const string ProductName = "2Icon";

    /// <summary>Точка входа CLI.</summary>
    /// <param name="args">Аргументы командной строки без имени исполняемого файла.</param>
    /// <returns>Код выхода процесса: 0 — успех, 1 — ошибки при обработке, 2 — неверные аргументы.</returns>
    public static int Run(string[] args)
    {
        if (args.Length == 0 || args.Contains("-h") || args.Contains("--help") || args.Contains("-?"))
        {
            PrintUsage(Console.Out);
            return args.Length == 0 ? 1 : 0;
        }

        CliOptions options;
        try
        {
            options = Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"{ProductName}: {ex.Message}");
            Console.Error.WriteLine($"Run '{ProductName} --help' for usage.");
            return 2;
        }

        if (options.Output is not null && options.Inputs.Count > 1 && !IsDirectory(options.Output))
        {
            Console.Error.WriteLine($"{ProductName}: --output accepts a file name only for a single input; " +
                                    "pass an existing directory to convert several files at once.");
            return 2;
        }

        var failures = 0;
        var produced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in options.Inputs)
        {
            try
            {
                Convert(input, options, produced);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                           or NotSupportedException or InvalidDataException
                                           or InvalidOperationException)
            {
                Console.Error.WriteLine($"{ProductName}: {input}: {ex.Message}");
                failures++;
            }
        }

        return failures == 0 ? 0 : 1;
    }

    /// <summary>Преобразует один входной файл в <c>.ico</c> и сообщает результат.</summary>
    /// <param name="input">Путь к исходному изображению.</param>
    /// <param name="options">Параметры запуска.</param>
    /// <param name="produced">Уже записанные в этом запуске файлы — для предупреждения о перезаписи.</param>
    private static void Convert(string input, CliOptions options, HashSet<string> produced)
    {
        var outputPath = ResolveOutputPath(input, options);
        var fullOutputPath = Path.GetFullPath(outputPath);

        if (!produced.Add(fullOutputPath))
        {
            Console.Error.WriteLine($"{ProductName}: warning: {outputPath} was already written in this run " +
                                    "(several inputs share the same file name); it will be overwritten.");
        }

        using var source = IconSource.Load(input);

        if (options.Verbose)
            Console.WriteLine($"{input}: aspect {source.AspectRatio.ToString("0.###", CultureInfo.InvariantCulture)}");

        var frames = new List<IcoFrame>(options.Sizes.Length);
        foreach (var size in options.Sizes)
        {
            using var bitmap = IconRenderer.Render(source, size, options.Fit, options.Padding, options.Background);
            var format = options.ForcedFormat ?? (size >= 256 ? FrameFormat.Png : FrameFormat.Bmp);
            var data = format == FrameFormat.Png ? IcoWriter.EncodePng(bitmap) : IcoWriter.EncodeDib(bitmap);
            frames.Add(new IcoFrame(size, size, format, data));
        }

        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        File.WriteAllBytes(outputPath, IcoWriter.Build(frames));

        var sizeList = string.Join(", ", frames.Select(f => f.Width));
        Console.WriteLine($"{outputPath}  [{sizeList}]  {new FileInfo(outputPath).Length:N0} bytes");
    }

    /// <summary>Определяет, задан ли путь как каталог (существующий или с завершающим разделителем).</summary>
    private static bool IsDirectory(string path) =>
        Directory.Exists(path) ||
        path.EndsWith(Path.DirectorySeparatorChar) ||
        path.EndsWith(Path.AltDirectorySeparatorChar);

    /// <summary>Вычисляет путь к выходному <c>.ico</c> для входного файла.</summary>
    private static string ResolveOutputPath(string input, CliOptions options)
    {
        var defaultName = Path.GetFileNameWithoutExtension(input) + ".ico";

        if (options.Output is null)
            return Path.ChangeExtension(input, ".ico")!;

        return IsDirectory(options.Output)
            ? Path.Combine(options.Output, defaultName)
            : options.Output;
    }

    /// <summary>Разбирает аргументы командной строки в <see cref="CliOptions"/>.</summary>
    /// <exception cref="ArgumentException">Аргументы некорректны или входной файл не найден.</exception>
    private static CliOptions Parse(string[] args)
    {
        var options = new CliOptions();
        var inputs = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            string Next(string name) => i + 1 < args.Length
                ? args[++i]
                : throw new ArgumentException($"{name} requires a value.");

            switch (arg)
            {
                case "-o":
                case "--output":
                    options.Output = Next(arg);
                    break;

                case "-s":
                case "--sizes":
                    options.Sizes = ParseSizes(Next(arg));
                    break;

                case "-b":
                case "--background":
                    options.Background = ParseColor(Next(arg));
                    break;

                case "-p":
                case "--padding":
                    options.Padding = ParsePadding(Next(arg));
                    break;

                case "-f":
                case "--fit":
                    options.Fit = ParseFit(Next(arg));
                    break;

                case "--png":
                    options.ForcedFormat = FrameFormat.Png;
                    break;

                case "--bmp":
                    options.ForcedFormat = FrameFormat.Bmp;
                    break;

                case "-v":
                case "--verbose":
                    options.Verbose = true;
                    break;

                case "-h":
                case "--help":
                case "-?":
                    PrintUsage(Console.Out);
                    Environment.Exit(0);
                    break;

                default:
                    if (arg.StartsWith('-') && arg.Length > 1)
                        throw new ArgumentException($"Unknown option '{arg}'.");
                    inputs.Add(arg);
                    break;
            }
        }

        if (inputs.Count == 0)
            throw new ArgumentException("No input files specified.");

        foreach (var input in inputs)
        {
            if (!File.Exists(input))
                throw new ArgumentException($"File not found: {input}");
        }

        options.Inputs.AddRange(inputs);
        return options;
    }

    /// <summary>Разбирает список размеров, разделённых запятыми, точками с запятой или пробелами.</summary>
    private static int[] ParseSizes(string value)
    {
        var sizes = new SortedSet<int>();
        foreach (var part in value.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            var token = part.Trim().TrimEnd('x', 'X');
            if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var size))
                throw new ArgumentException($"'{part}' is not a valid size.");

            if (size is < 1 or > 256)
                throw new ArgumentException($"Size {size} is out of range; an .ico frame must be 1..256 pixels.");

            sizes.Add(size);
        }

        if (sizes.Count == 0)
            throw new ArgumentException("At least one size is required.");

        return [.. sizes];
    }

    /// <summary>Разбирает отступ: доля кадра (<c>0.1</c>) или проценты (<c>10%</c>).</summary>
    private static float ParsePadding(string value)
    {
        if (!float.TryParse(value.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var padding))
            throw new ArgumentException($"'{value}' is not a valid padding value.");

        if (value.TrimEnd().EndsWith('%'))
            padding /= 100f;

        if (padding is < 0f or > 0.45f)
            throw new ArgumentException("Padding must be between 0 and 45% of the frame size.");

        return padding;
    }

    /// <summary>Разбирает режим вписывания изображения в кадр.</summary>
    private static FitMode ParseFit(string value) => value.ToLowerInvariant() switch
    {
        "contain" or "fit" => FitMode.Contain,
        "cover" or "fill" => FitMode.Cover,
        "stretch" => FitMode.Stretch,
        _ => throw new ArgumentException($"Unknown fit mode '{value}'; use contain, cover or stretch."),
    };

    /// <summary>Разбирает цвет: имя, <c>#RGB</c>, <c>#RRGGBB</c> или <c>#AARRGGBB</c>.</summary>
    private static SKColor ParseColor(string value)
    {
        var text = value.Trim();

        if (text.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("transparent", StringComparison.OrdinalIgnoreCase))
            return SKColors.Transparent;

        if (text.StartsWith('#') || text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            var hex = text.TrimStart('#');
            if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                hex = hex[2..];

            if (hex.Length is 3)
                hex = string.Concat(hex.Select(c => new string(c, 2)));

            if (hex.Length is 6 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
                return new SKColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

            if (hex.Length is 8 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var argb))
                return new SKColor((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb, (byte)(argb >> 24));
        }

        if (SKColor.TryParse(text, out var named))
            return named;

        throw new ArgumentException($"'{value}' is not a valid colour; use a name, #RRGGBB or #AARRGGBB.");
    }

    /// <summary>Выводит справку по использованию утилиты.</summary>
    private static void PrintUsage(TextWriter writer)
    {
        var text = new StringBuilder()
            .AppendLine($"{ProductName} {typeof(Cli).Assembly.GetName().Version?.ToString(3)} - создание многоразмерных .ico файлов из PNG, BMP и SVG.")
            .AppendLine()
            .AppendLine("Использование:")
            .AppendLine($"  {ProductName} <input>... [-o <file|dir>] [-s <sizes>] [-b <colour>] [-p <padding>] [-f <fit>] [--png|--bmp]")
            .AppendLine()
            .AppendLine("Параметры:")
            .AppendLine("  -o, --output <path>   Выходной .ico-файл или существующий каталог для результатов.")
            .AppendLine("                        По умолчанию: рядом с каждым входным файлом, с расширением .ico.")
            .AppendLine("  -s, --sizes <list>    Размеры кадров в пикселях через запятую (1..256).")
            .AppendLine("                        По умолчанию: 16,24,32,48,64,128,256")
            .AppendLine("  -b, --background <c>  Цвет заливки под изображением, например #FFFFFF. По умолчанию: прозрачный.")
            .AppendLine("  -p, --padding <n>     Отступ вокруг изображения: доля (0.1) или проценты (10%). По умолчанию: 0")
            .AppendLine("  -f, --fit <mode>      Как изображение неквадратной формы заполняет квадратный кадр:")
            .AppendLine("                        contain (по умолчанию), cover, stretch")
            .AppendLine("      --png             Сохранять каждый кадр как PNG.")
            .AppendLine("      --bmp             Сохранять каждый кадр как 32-битный DIB (наилучшая совместимость).")
            .AppendLine("                        По умолчанию: DIB для размеров меньше 256 px, PNG для 256 px.")
            .AppendLine("  -v, --verbose         Выводить дополнительную информацию.")
            .AppendLine("  -h, --help            Показать эту справку.")
            .AppendLine()
            .AppendLine("Примеры:")
            .AppendLine($"  {ProductName} logo.svg")
            .AppendLine($"  {ProductName} app.png -s 16,32,48,256")
            .AppendLine($"  {ProductName} *.png -o icons")
            .AppendLine($"  {ProductName} logo.svg -b #0B1F33 -p 8%")
            .AppendLine()
            .AppendLine("Векторные SVG растрируются сразу в каждом размере кадра, поэтому иконки остаются чёткими.");
        writer.Write(text);
    }
}
