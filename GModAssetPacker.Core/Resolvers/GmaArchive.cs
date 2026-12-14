using System.Buffers.Binary;
using System.Text;

namespace GModAssetPacker.Core.Resolvers;

/// <summary>
/// Чтение аддона в формате GMA (<c>.gma</c>) — так упакованы аддоны из мастерской Steam.
/// </summary>
/// <remarks>
/// <para>
/// Формат: сигнатура <c>GMAD</c>, версия, идентификатор автора, метка времени, строки описания,
/// затем таблица файлов и следом их содержимое подряд, без сжатия.
/// </para>
/// <para>
/// Таблица файлов читается целиком при открытии (это десятки килобайт на крупный аддон),
/// а содержимое — по требованию: смещение файла считается как начало данных плюс сумма
/// размеров предыдущих записей. Аддон на гигабайт в память не копируется.
/// </para>
/// </remarks>
public sealed class GmaArchive : IAssetArchive
{
    private const uint MagicValue = 0x44414D47; // "GMAD" в little-endian

    private readonly Dictionary<string, (long Offset, long Size)> _entries;
    private readonly object _gate = new();
    private readonly string _filePath;

    private GmaArchive(string filePath, int version, string? name, string? author, Dictionary<string, (long, long)> entries)
    {
        _filePath = filePath;
        Version = version;
        Name = name;
        Author = author;
        _entries = entries;
    }

    /// <inheritdoc />
    public string FilePath => _filePath;

    /// <inheritdoc />
    public int Count => _entries.Count;

    /// <summary>Версия формата GMA (обычно 3).</summary>
    public int Version { get; }

    /// <summary>Название аддона из заголовка.</summary>
    public string? Name { get; }

    /// <summary>Автор аддона из заголовка.</summary>
    public string? Author { get; }

    /// <summary>Находит все <c>.gma</c> в каталоге и его подкаталогах (не глубже <paramref name="maxDepth"/>).</summary>
    public static IEnumerable<string> FindArchives(string directory, int maxDepth = 3)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var found = new List<string>();
        Collect(directory, 0, maxDepth, found);
        return found.OrderBy(static path => path, StringComparer.OrdinalIgnoreCase);
    }

    private static void Collect(string directory, int depth, int maxDepth, List<string> found)
    {
        try
        {
            found.AddRange(Directory.EnumerateFiles(directory, "*.gma", SearchOption.TopDirectoryOnly));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return;
        }

        if (depth >= maxDepth)
        {
            return;
        }

        foreach (var sub in SafeDirectories(directory))
        {
            Collect(sub, depth + 1, maxDepth, found);
        }
    }

    private static string[] SafeDirectories(string directory)
    {
        try
        {
            return Directory.EnumerateDirectories(directory).ToArray();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    /// <summary>Открывает GMA и читает таблицу файлов.</summary>
    /// <exception cref="InvalidDataException">Файл не является GMA или повреждён.</exception>
    public static GmaArchive Open(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        Span<byte> header = stackalloc byte[21];
        if (stream.Read(header) < header.Length)
        {
            throw new InvalidDataException($"«{Path.GetFileName(filePath)}» слишком мал для GMA.");
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != MagicValue)
        {
            throw new InvalidDataException($"«{Path.GetFileName(filePath)}» не является GMA (нет сигнатуры GMAD).");
        }

        var version = header[4];

        if (version is < 1 or > 3)
        {
            throw new InvalidDataException($"Неподдерживаемая версия GMA: {version}.");
        }

        // После сигнатуры и версии: steamid (8) и метка времени (8).
        stream.Position = 21;

        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        // В версии 2 и выше перед названием лежит список требуемого контента.
        if (version > 1)
        {
            _ = ReadNullTerminatedString(reader);
        }

        var name = ReadNullTerminatedString(reader);
        _ = ReadNullTerminatedString(reader); // описание
        var author = ReadNullTerminatedString(reader);
        _ = reader.ReadInt32();               // версия аддона

        var fileCount = reader.ReadInt32();
        if (fileCount < 0 || fileCount > 2_000_000)
        {
            throw new InvalidDataException($"«{Path.GetFileName(filePath)}»: неправдоподобное число файлов ({fileCount}).");
        }

        var entries = new Dictionary<string, (long, long)>(fileCount, StringComparer.Ordinal);
        var index = new List<(string Name, long Size)>(fileCount);

        for (var i = 0; i < fileCount; i++)
        {
            var fileName = ReadNullTerminatedString(reader);
            var size = reader.ReadInt64();
            _ = reader.ReadUInt32(); // контрольная сумма записи

            if (size < 0 || fileName.Length == 0)
            {
                throw new InvalidDataException($"«{Path.GetFileName(filePath)}»: повреждена запись индекса {i}.");
            }

            index.Add((fileName, size));
        }

        // Содержимое идёт сразу за таблицей, подряд, в том же порядке.
        var dataStart = stream.Position;

        foreach (var (fileName, size) in index)
        {
            var key = fileName.Replace('\\', '/').TrimStart('/').ToLowerInvariant();

            if (dataStart + size > stream.Length)
            {
                throw new InvalidDataException($"«{Path.GetFileName(filePath)}»: файл «{fileName}» выходит за границы архива.");
            }

            entries[key] = (dataStart, size);
            dataStart += size;
        }

        return new GmaArchive(filePath, version, name, author, entries);
    }

    /// <inheritdoc />
    public bool Contains(string logicalPath) => _entries.ContainsKey(Normalize(logicalPath));

    /// <inheritdoc />
    public bool TryGetSize(string logicalPath, out long size)
    {
        if (_entries.TryGetValue(Normalize(logicalPath), out var entry))
        {
            size = entry.Size;
            return true;
        }

        size = 0;
        return false;
    }

    /// <inheritdoc />
    public Stream OpenRead(string logicalPath)
    {
        if (!_entries.TryGetValue(Normalize(logicalPath), out var entry))
        {
            throw new FileNotFoundException($"Файл «{logicalPath}» отсутствует в {Path.GetFileName(_filePath)}.");
        }

        lock (_gate)
        {
            var stream = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            stream.Position = entry.Offset;

            // Отдаём окно нужной длины: вызывающий код читает файл целиком и не должен
            // случайно захватить содержимое следующей записи.
            return new Scanners.Bsp.SubStream(stream, entry.Offset, entry.Size);
        }
    }

    /// <inheritdoc />
    public IEnumerable<ArchiveEntry> EnumerateEntries()
    {
        foreach (var (path, entry) in _entries)
        {
            yield return new ArchiveEntry(path, entry.Size);
        }
    }

    /// <summary>Читает строку с завершающим нулём.</summary>
    private static string ReadNullTerminatedString(BinaryReader reader)
    {
        var buffer = new List<byte>(64);

        while (true)
        {
            int value;

            try
            {
                value = reader.ReadByte();
            }
            catch (EndOfStreamException)
            {
                throw new InvalidDataException("Обрыв строки в заголовке GMA.");
            }

            if (value == 0)
            {
                break;
            }

            buffer.Add((byte)value);

            if (buffer.Count > 8192)
            {
                throw new InvalidDataException("Слишком длинная строка в заголовке GMA.");
            }
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/').ToLowerInvariant();

    /// <inheritdoc />
    public void Dispose()
    {
        // Файл открывается заново на каждое чтение, поэтому освобождать нечего.
        // Метод нужен, чтобы архивы разных форматов использовались единообразно.
    }
}
