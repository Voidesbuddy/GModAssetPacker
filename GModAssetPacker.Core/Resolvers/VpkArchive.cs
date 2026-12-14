using System.Buffers.Binary;
using System.Text;

namespace GModAssetPacker.Core.Resolvers;

/// <summary>Файл внутри VPK-архива.</summary>
/// <param name="LogicalPath">Путь внутри игры в нижнем регистре (как ключ в архиве).</param>
/// <param name="Directory">Каталог внутри архива (без завершающего слэша).</param>
/// <param name="FileName">Имя файла с расширением.</param>
/// <param name="ArchiveIndex">Номер тома: <c>0x7FFF</c> — данные целиком в заголовке дерева.</param>
/// <param name="Offset">Смещение данных в файле тома.</param>
/// <param name="Length">Длина данных в файле тома.</param>
/// <param name="Preload">Данные, записанные прямо в дереве архива (идут перед данными тома).</param>
public readonly record struct VpkEntry(
    string LogicalPath,
    string Directory,
    string FileName,
    int ArchiveIndex,
    uint Offset,
    uint Length,
    byte[] Preload)
{
    /// <summary>Полный размер файла.</summary>
    public long Size => Preload.Length + Length;

    /// <summary>Данные лежат только в preload — том открывать не нужно.</summary>
    public bool IsPreloadOnly => ArchiveIndex == VpkIndexPreload;

    /// <summary>Значение <see cref="ArchiveIndex"/>, означающее «только preload».</summary>
    public const int VpkIndexPreload = 0x7FFF;
}

/// <summary>
/// Чтение VPK-архива Source (версии 1 и 2).
/// </summary>
/// <remarks>
/// У VPK дерево хранится в отдельном файле <c>*_dir.vpk</c>, а данные — в томах
/// <c>pak01_000.vpk</c>, <c>pak01_001.vpk</c> и т. д. Дерево читается один раз и держится
/// в памяти (это десятки тысяч записей), тома открываются по требованию.
/// </remarks>
public sealed class VpkArchive : IAssetArchive
{
    private const uint Signature = 0x55AA1234;
    private const ushort TerminatorEndOfDirectory = 0xFFFF;
    private const ushort TerminatorEndOfTree = 0x7FFF;

    private readonly Dictionary<string, VpkEntry> _entries;
    private readonly Dictionary<int, (FileStream Stream, long BaseOffset)> _archives = [];
    private readonly string _directory;
    private readonly string _archivePrefix;
    private readonly long _dataSectionStart;

    private VpkArchive(string dirFilePath, int version, Dictionary<string, VpkEntry> entries, long dataSectionStart)
    {
        FilePath = dirFilePath;
        Version = version;
        _entries = entries;
        _dataSectionStart = dataSectionStart;

        _directory = Path.GetDirectoryName(dirFilePath) ?? string.Empty;

        var fileName = Path.GetFileName(dirFilePath);
        _archivePrefix = fileName.EndsWith("_dir.vpk", StringComparison.OrdinalIgnoreCase)
            ? fileName[..^"_dir.vpk".Length]
            : Path.GetFileNameWithoutExtension(dirFilePath);
    }

    /// <summary>Путь к открытому <c>*_dir.vpk</c>.</summary>
    public string FilePath { get; }

    /// <summary>Версия архива (1 или 2).</summary>
    public int Version { get; }

    /// <summary>Все файлы архива, ключ — путь в нижнем регистре.</summary>
    public IReadOnlyDictionary<string, VpkEntry> Entries => _entries;

    /// <summary>Сколько файлов в архиве.</summary>
    public int Count => _entries.Count;

    /// <summary>Возвращает размер файла, если он есть в архиве.</summary>
    public bool TryGetSize(string logicalPath, out long size)
    {
        if (_entries.TryGetValue(NormalizeKey(logicalPath), out var entry))
        {
            size = entry.Size;
            return true;
        }

        size = 0;
        return false;
    }

    /// <summary>Является ли файл «оглавлением» VPK.</summary>
    public static bool IsDirectoryVpk(string filePath)
        => Path.GetExtension(filePath).Equals(".vpk", StringComparison.OrdinalIgnoreCase)
           && Path.GetFileNameWithoutExtension(filePath).EndsWith("_dir", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Находит VPK-архивы в каталоге (без рекурсии).
    /// </summary>
    /// <remarks>
    /// Сначала берутся штатные <c>*_dir.vpk</c> — так упаковывает <c>vpk.exe</c>. Если их нет,
    /// проверяются остальные <c>.vpk</c>: некоторые инструменты собирают архив одним файлом
    /// без суффикса <c>_dir</c>. Тома <c>pak01_000.vpk</c> пропускаются — заголовка у них нет.
    /// </remarks>
    public static IEnumerable<string> FindArchives(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var all = Directory
            .EnumerateFiles(directory, "*.vpk", SearchOption.TopDirectoryOnly)
            .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var directories = all.Where(IsDirectoryVpk).ToList();
        if (directories.Count > 0)
        {
            return directories;
        }

        return all.Where(static path => !LooksLikeVolumePart(path));
    }

    /// <summary>Похоже ли имя на том многотомного архива: <c>pak01_000.vpk</c>.</summary>
    private static bool LooksLikeVolumePart(string filePath)
    {
        var name = Path.GetFileNameWithoutExtension(filePath);
        var underscore = name.LastIndexOf('_');

        if (underscore < 0 || underscore == name.Length - 1)
        {
            return false;
        }

        var suffix = name[(underscore + 1)..];

        return suffix.Length == 3 && suffix.All(char.IsAsciiDigit);
    }

    /// <summary>Открывает архив и разбирает дерево.</summary>
    /// <exception cref="InvalidDataException">Файл не является VPK или дерево повреждено.</exception>
    public static VpkArchive Open(string dirFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dirFilePath);

        using var stream = new FileStream(dirFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        Span<byte> header = stackalloc byte[28];
        var headerRead = stream.Read(header);
        if (headerRead < 12)
        {
            throw new InvalidDataException($"«{Path.GetFileName(dirFilePath)}» слишком мал для VPK.");
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Signature)
        {
            throw new InvalidDataException($"«{Path.GetFileName(dirFilePath)}» не является VPK (нет сигнатуры).");
        }

        var version = (int)BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        var treeSize = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);

        // Версия 2 добавляет после дерева секции данных/MD5/подписи — для чтения дерева они не нужны.
        var treeOffset = version switch
        {
            1 => 12,
            2 => 28,
            _ => throw new InvalidDataException($"Неподдерживаемая версия VPK: {version}."),
        };

        if (version == 2 && headerRead < 28)
        {
            throw new InvalidDataException($"«{Path.GetFileName(dirFilePath)}»: обрезанный заголовок VPK v2.");
        }

        if (treeSize == 0 || treeSize > stream.Length - treeOffset)
        {
            throw new InvalidDataException($"«{Path.GetFileName(dirFilePath)}»: некорректный размер дерева ({treeSize}).");
        }

        var tree = new byte[treeSize];
        stream.Position = treeOffset;

        var total = 0;
        while (total < tree.Length)
        {
            var read = stream.Read(tree, total, tree.Length - total);
            if (read == 0)
            {
                throw new InvalidDataException($"«{Path.GetFileName(dirFilePath)}»: дерево обрезано.");
            }

            total += read;
        }

        var entries = ParseTree(tree);
        return new VpkArchive(dirFilePath, version, entries, treeOffset + treeSize);
    }

    /// <summary>Есть ли файл в архиве.</summary>
    public bool Contains(string logicalPath) => _entries.ContainsKey(NormalizeKey(logicalPath));

    /// <summary>Пробует получить запись по пути.</summary>
    public bool TryGetEntry(string logicalPath, out VpkEntry entry)
        => _entries.TryGetValue(NormalizeKey(logicalPath), out entry);

    /// <summary>Читает файл целиком.</summary>
    /// <exception cref="FileNotFoundException">Файла нет в архиве или отсутствует нужный том.</exception>
    public byte[] ReadAllBytes(string logicalPath)
    {
        if (!TryGetEntry(logicalPath, out var entry))
        {
            throw new FileNotFoundException($"Файл «{logicalPath}» отсутствует в {Path.GetFileName(FilePath)}.");
        }

        if (entry.IsPreloadOnly)
        {
            return entry.Preload;
        }

        var result = new byte[entry.Size];
        entry.Preload.CopyTo(result, 0);

        if (entry.Length > 0)
        {
            var (archive, baseOffset) = GetArchiveStream(entry.ArchiveIndex);
            archive.Position = baseOffset + entry.Offset;

            var read = 0;
            while (read < entry.Length)
            {
                var chunk = archive.Read(result, entry.Preload.Length + read, (int)entry.Length - read);
                if (chunk == 0)
                {
                    throw new InvalidDataException(
                        $"«{logicalPath}»: том {entry.ArchiveIndex} обрезан ({read} из {entry.Length} байт).");
                }

                read += chunk;
            }
        }

        return result;
    }

    /// <summary>Открывает файл как поток только для чтения.</summary>
    public Stream OpenRead(string logicalPath) => new MemoryStream(ReadAllBytes(logicalPath), writable: false);

    /// <inheritdoc />
    public IEnumerable<ArchiveEntry> EnumerateEntries()
    {
        foreach (var (path, entry) in _entries)
        {
            yield return new ArchiveEntry(path, entry.Size);
        }
    }

    /// <summary>Разбирает дерево. Формат: записи фиксированного заголовка + строки + preload.</summary>
    private static Dictionary<string, VpkEntry> ParseTree(byte[] tree)
    {
        var entries = new Dictionary<string, VpkEntry>(StringComparer.Ordinal);
        var position = 0;

        while (position + 18 <= tree.Length)
        {
            var preloadBytes = BinaryPrimitives.ReadUInt16LittleEndian(tree.AsSpan(position + 4, 2));
            var archiveIndex = BinaryPrimitives.ReadUInt16LittleEndian(tree.AsSpan(position + 6, 2));
            var entryOffset = BinaryPrimitives.ReadUInt32LittleEndian(tree.AsSpan(position + 8, 4));
            var entryLength = BinaryPrimitives.ReadUInt32LittleEndian(tree.AsSpan(position + 12, 4));
            var terminator = BinaryPrimitives.ReadUInt16LittleEndian(tree.AsSpan(position + 16, 2));

            position += 18;

            if (terminator == TerminatorEndOfTree)
            {
                break;
            }

            if (terminator == TerminatorEndOfDirectory)
            {
                continue;
            }

            var extension = ReadNullTerminated(tree, ref position);
            var directory = ReadNullTerminated(tree, ref position);
            var fileName = ReadNullTerminated(tree, ref position);

            if (position + preloadBytes > tree.Length)
            {
                break;
            }

            var preload = tree.AsSpan(position, preloadBytes).ToArray();
            position += preloadBytes;

            var directoryPart = directory is " " or "" ? string.Empty : directory.Replace('\\', '/').Trim('/');
            var fullName = extension.Length == 0 ? fileName : string.Concat(fileName, ".", extension);
            var logicalPath = directoryPart.Length == 0 ? fullName : string.Concat(directoryPart, "/", fullName);

            logicalPath = logicalPath.ToLowerInvariant();

            if (logicalPath.Length == 0)
            {
                continue;
            }

            entries[logicalPath] = new VpkEntry(logicalPath, directoryPart, fullName, archiveIndex, entryOffset, entryLength, preload);
        }

        return entries;
    }

    private static string ReadNullTerminated(byte[] buffer, ref int position)
    {
        var start = position;

        while (position < buffer.Length && buffer[position] != 0)
        {
            position++;
        }

        var value = Encoding.UTF8.GetString(buffer, start, position - start);
        position++; // пропускаем завершающий ноль
        return value;
    }

    /// <summary>
    /// Открывает файл с данными тома по номеру и держит его открытым.
    /// </summary>
    /// <remarks>
    /// Данные лежат либо в отдельном томе (<c>pak01_000.vpk</c>) — так упаковывает <c>vpk.exe</c>
    /// большие архивы, — либо сразу за деревом в самом <c>*_dir.vpk</c> (маленькие аддонские VPK).
    /// Во втором случае смещения отсчитываются от конца дерева, поэтому возвращается база.
    /// </remarks>
    private (FileStream Stream, long BaseOffset) GetArchiveStream(int archiveIndex)
    {
        if (_archives.TryGetValue(archiveIndex, out var existing))
        {
            return existing;
        }

        var archivePath = Path.Combine(_directory, $"{_archivePrefix}_{archiveIndex:000}.vpk");

        var result = File.Exists(archivePath)
            ? ((FileStream, long))(new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read), 0)
            : (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read), _dataSectionStart);

        _archives.Add(archiveIndex, result);
        return result;
    }

    private static string NormalizeKey(string path)
        => path.Replace('\\', '/').TrimStart('/').ToLowerInvariant();

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var (stream, _) in _archives.Values)
        {
            stream.Dispose();
        }

        _archives.Clear();
    }
}