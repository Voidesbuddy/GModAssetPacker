namespace GModAssetPacker.Core.Resolvers;

/// <summary>Файл, попавший в индекс: где лежит и как его открыть.</summary>
public sealed class IndexedFile
{
    internal IndexedFile(
        string relativePath,
        string container,
        bool isStock,
        string physicalPath,
        long size,
        Func<Stream> open,
        string identity)
    {
        RelativePath = relativePath;
        FileName = System.IO.Path.GetFileName(relativePath);
        Container = container;
        IsStock = isStock;
        PhysicalPath = physicalPath;
        Size = size;
        Open = open;
        Identity = identity;
    }

    /// <summary>Устойчивый признак самого файла, а не пути, по которому его искали.</summary>
    public string Identity { get; }

    /// <summary>Путь относительно корня поиска, в нижнем регистре.</summary>
    public string RelativePath { get; }

    /// <summary>Только имя файла с расширением.</summary>
    public string FileName { get; }

    /// <summary>Где найден: подпись корня или имя архива.</summary>
    public string Container { get; }

    /// <summary>Файл лежит в стандартном контенте игры.</summary>
    public bool IsStock { get; }

    /// <summary>Файл на диске: сам ассет или архив.</summary>
    public string PhysicalPath { get; }

    /// <summary>Размер в байтах.</summary>
    public long Size { get; }

    /// <summary>Открывает содержимое.</summary>
    public Func<Stream> Open { get; }
}

/// <summary>
/// Индекс всех файлов контента с поиском по имени — как поиск в проводнике.
/// </summary>
/// <remarks>
/// <para>
/// Точное совпадение пути работает быстрее и точнее, поэтому оно проверяется первым.
/// Индекс нужен как запасной вариант: если карта ссылается на
/// <c>materials/models/props_c17/canister01a.vmt</c>, а файл лежит в аддоне как
/// <c>props_c17/canister01a.vmt</c> или вообще без каталога <c>materials</c>,
/// поиск по имени всё равно его найдёт.
/// </para>
/// <para>
/// Индекс держит в памяти только пути и способ открытия, поэтому даже сотни тысяч файлов
/// занимают десятки мегабайт.
/// </para>
/// </remarks>
public sealed class GameFileIndex
{
    private readonly Dictionary<string, List<IndexedFile>> _byName = new(StringComparer.Ordinal);

    /// <summary>Сколько файлов в индексе.</summary>
    public int FileCount { get; private set; }

    /// <summary>Добавляет файл в индекс.</summary>
    /// <param name="relativePath">Путь относительно корня поиска.</param>
    /// <param name="container">Подпись источника для отчёта.</param>
    /// <param name="isStock">Файл из стандартного контента.</param>
    /// <param name="physicalPath">Файл на диске.</param>
    /// <param name="size">Размер в байтах.</param>
    /// <param name="open">Как открыть содержимое.</param>
    /// <param name="identity">Признак самого файла; по умолчанию совпадает с путём на диске.</param>
    public void Add(
        string relativePath,
        string container,
        bool isStock,
        string physicalPath,
        long size,
        Func<Stream> open,
        string? identity = null)
    {
        var key = Normalize(relativePath);

        if (key.Length == 0)
        {
            return;
        }

        var fileName = System.IO.Path.GetFileName(key);

        if (fileName.Length == 0)
        {
            return;
        }

        if (!_byName.TryGetValue(fileName, out var list))
        {
            list = [];
            _byName.Add(fileName, list);
        }

        list.Add(new IndexedFile(key, container, isStock, physicalPath, size, open, identity ?? physicalPath));
        FileCount++;
    }

    /// <summary>
    /// Ищет файл по пути из карты, допуская другое расположение каталогов.
    /// </summary>
    /// <param name="logicalPath">Путь, который записан в карте.</param>
    /// <param name="match">Найденный файл.</param>
    /// <param name="precision">Насколько уверенно найдено совпадение.</param>
    public bool TryFind(string logicalPath, out IndexedFile? match, out IndexMatchPrecision precision)
    {
        match = null;
        precision = IndexMatchPrecision.None;

        var key = Normalize(logicalPath);

        if (key.Length == 0)
        {
            return false;
        }

        var fileName = System.IO.Path.GetFileName(key);

        if (!_byName.TryGetValue(fileName, out var candidates) || candidates.Count == 0)
        {
            return false;
        }

        // 1. Полное совпадение пути — это уже не догадка.
        var exact = candidates.FirstOrDefault(c => c.RelativePath == key);
        if (exact is not null)
        {
            match = exact;
            precision = IndexMatchPrecision.ExactPath;
            return true;
        }

        // 2. Путь из карты является хвостом индексированного: materials/a/b.vmt ← addon/materials/a/b.vmt.
        var suffixed = candidates.Where(c => c.RelativePath.EndsWith("/" + key, StringComparison.Ordinal)).ToList();
        if (suffixed.Count > 0)
        {
            match = Pick(suffixed);
            precision = IndexMatchPrecision.PathSuffix;
            return true;
        }

        // 3. Совпадает хвост каталогов: в карте models/props/x.mdl, в аддоне props/x.mdl.
        var directoryTail = DirectoryTail(key);
        var tail = candidates
            .Where(c => c.RelativePath == directoryTail || c.RelativePath.EndsWith("/" + directoryTail, StringComparison.Ordinal))
            .ToList();

        if (tail.Count > 0)
        {
            match = Pick(tail);
            precision = IndexMatchPrecision.DirectoryTail;
            return true;
        }

        // 4. Совпало только имя файла: берём самый правдоподобный вариант.
        match = Pick(candidates);
        precision = candidates.Count == 1 ? IndexMatchPrecision.FileName : IndexMatchPrecision.FileNameAmbiguous;
        return true;
    }

    /// <summary>Сколько файлов с таким именем есть в индексе.</summary>
    public int CountByName(string fileName)
        => _byName.TryGetValue(System.IO.Path.GetFileName(Normalize(fileName)), out var list) ? list.Count : 0;

    /// <summary>
    /// Выбирает лучшего кандидата: не из стандартного контента, ближе к ожидаемому каталогу
    /// и с более коротким путём.
    /// </summary>
    private static IndexedFile Pick(List<IndexedFile> candidates)
    {
        IndexedFile? best = null;
        var bestScore = int.MinValue;

        foreach (var candidate in candidates)
        {
            var score = 0;

            // Стандартный контент менее вероятен: карта обычно ссылается на своё.
            if (candidate.IsStock)
            {
                score -= 40;
            }

            // Путь с ожидаемым каталогом ассетов правдоподобнее.
            if (HasAssetFolderInPath(candidate.RelativePath))
            {
                score += 25;
            }

            // Короткий путь ближе к каноническому виду.
            score -= candidate.RelativePath.Length / 4;

            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        return best!;
    }

    private static bool HasAssetFolderInPath(string path)
        => AssetFolderMarkers.Any(marker => path.StartsWith(marker, StringComparison.Ordinal)
                                            || path.Contains("/" + marker, StringComparison.Ordinal));

    private static readonly string[] AssetFolderMarkers =
    [
        "materials/", "models/", "sound/", "particles/", "sprites/", "resource/",
    ];

    /// <summary>Возвращает последние два сегмента пути: для <c>models/props_c17/canister01a.vmt</c> это <c>props_c17/canister01a.vmt</c>.</summary>
    private static string DirectoryTail(string path)
    {
        var lastSlash = path.LastIndexOf('/');

        if (lastSlash <= 0)
        {
            return path;
        }

        var start = path.LastIndexOf('/', lastSlash - 1) + 1;
        return path[start..];
    }

    private static string Normalize(string path)
        => path.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
}

/// <summary>Насколько точно индекс сопоставил файл.</summary>
public enum IndexMatchPrecision
{
    /// <summary>Совпадений нет.</summary>
    None = 0,

    /// <summary>Путь совпал полностью.</summary>
    ExactPath = 1,

    /// <summary>Путь из карты — хвост индексированного пути.</summary>
    PathSuffix = 2,

    /// <summary>Совпал хвост каталогов.</summary>
    DirectoryTail = 3,

    /// <summary>Совпало только имя файла, кандидат был один.</summary>
    FileName = 4,

    /// <summary>Совпало только имя, и таких файлов несколько.</summary>
    FileNameAmbiguous = 5,
}
