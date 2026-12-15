using GModAssetPacker.Core.Filters;
using GModAssetPacker.Core.Scanners;

namespace GModAssetPacker.Core.Resolvers;

/// <summary>Ищет файлы ассетов в установленной игре: сначала в папках, потом в архивах.</summary>
public interface IGamePathResolver : IGameContentProbe
{
    /// <summary>Корни поиска в порядке приоритета.</summary>
    IReadOnlyList<GameSearchPath> SearchPaths { get; }

    /// <summary>Сколько архивов доступно (VPK и GMA).</summary>
    int ArchiveCount { get; }

    /// <summary>Находит ассет по пути внутри игры. <see langword="null"/> — файла нет нигде.</summary>
    /// <param name="logicalPath">Путь внутри игры.</param>
    /// <param name="preferredContainer">
    /// Контейнер, который нужно проверить первым. Нужен для частей моделей: <c>.mdl</c>, <c>.vvd</c>
    /// и <c>.vtx</c> должны быть из одного источника, иначе версии не совпадут.
    /// </param>
    ResolvedAsset? Resolve(string logicalPath, string? preferredContainer = null);
}

/// <summary>
/// Реализация поиска: обход корней в порядке приоритета, в каждом — сначала россыпь файлов, затем архивы.
/// </summary>
/// <remarks>
/// <para>
/// Порядок важен: движок берёт первый найденный файл, поэтому аддоны должны идти раньше
/// базовой игры. Архивы открываются лениво — при первом обращении, иначе старт на большой
/// установке занимал бы секунды.
/// </para>
/// <para>
/// Стандартным контентом считается файл, найденный в архиве стандартного корня: Valve поставляет
/// базовые материалы и модели архивами, а всё, что лежит на диске россыпью, — это либо
/// распакованный контент, либо то, что маппер положил сам.
/// </para>
/// </remarks>
public sealed class GamePathResolver : IGamePathResolver, IDisposable
{
    private readonly List<SearchRoot> _roots = [];
    private readonly object _gate = new();
    private readonly bool _searchByName;

    private GameFileIndex? _index;
    private bool _disposed;

    /// <summary>Создаёт резолвер по списку корней поиска.</summary>
    /// <param name="searchPaths">Корни в порядке приоритета; пустые и несуществующие пропускаются.</param>
    /// <param name="searchByName">
    /// Искать по имени файла, когда точный путь не совпал. Это медленнее на старте
    /// (нужно проиндексировать контент), но находит ассеты при любой раскладке папок.
    /// </param>
    public GamePathResolver(IEnumerable<GameSearchPath> searchPaths, bool searchByName = true)
    {
        ArgumentNullException.ThrowIfNull(searchPaths);

        _searchByName = searchByName;

        foreach (var path in searchPaths)
        {
            var exists = Directory.Exists(path.Root) || File.Exists(path.Root);

            if (!string.IsNullOrWhiteSpace(path.Root) && exists)
            {
                _roots.Add(new SearchRoot(path));
            }
        }
    }

    /// <summary>Сколько файлов попало в индекс поиска по имени.</summary>
    public int IndexedFileCount => _index?.FileCount ?? 0;

    /// <summary>Индекс готов и может использоваться.</summary>
    public bool IsIndexReady => _index is not null;

    /// <inheritdoc />
    public IReadOnlyList<GameSearchPath> SearchPaths => _roots.Select(static root => root.Path).ToArray();

    /// <inheritdoc />
    public int ArchiveCount
    {
        get
        {
            lock (_gate)
            {
                return _roots.Sum(static root => root.Archives.Length);
            }
        }
    }

    /// <summary>Сколько корней поиска реально используется.</summary>
    public int RootCount => _roots.Count;

    /// <summary>Загружает оглавления всех архивов заранее, проверяя их читаемость.</summary>
    public void PreloadArchives()
    {
        lock (_gate)
        {
            foreach (var root in _roots)
            {
                foreach (var archive in root.Archives)
                {
                    _ = archive.Value;
                }
            }
        }
    }

    /// <summary>
    /// Возвращает список мест поиска для интерфейса: пользователю нужно видеть, куда программа
    /// смотрела, когда ассеты не нашлись.
    /// </summary>
    public IReadOnlyList<string> DescribeSources()
    {
        var result = new List<string>(_roots.Count);

        foreach (var root in _roots)
        {
            var label = root.Path.Label;
            var archives = root.Archives.Length;

            var kind = File.Exists(root.Path.Root)
                ? "архив"
                : archives > 0 ? $"папка + архивов: {archives}" : "папка";

            var stock = root.Path.IsStock ? " · стандартный контент" : string.Empty;

            result.Add($"{label} — {kind}{stock}");
        }

        return result;
    }

    /// <summary>
    /// Строит индекс всех файлов контента для поиска по имени.
    /// </summary>
    /// <remarks>
    /// Обходятся все корни: россыпь файлов на диске и содержимое архивов VPK и GMA.
    /// Индексируются только файлы с расширениями ассетов, иначе в индекс попал бы
    /// весь мусор из папки игры.
    /// </remarks>
    public void BuildIndex(IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!_searchByName || _index is not null)
        {
            return;
        }

        lock (_gate)
        {
            if (_index is not null)
            {
                return;
            }

            var index = new GameFileIndex();
            var roots = _roots.ToArray();

            for (var i = 0; i < roots.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var root = roots[i];
                progress?.Report(new ScanProgress("Индекс файлов", i, roots.Length, root.Path.Label));

                IndexRoot(root, index, cancellationToken);
            }

            _index = index;
            progress?.Report(new ScanProgress("Индекс файлов", roots.Length, roots.Length, $"файлов: {index.FileCount}"));
        }
    }

    private static void IndexRoot(SearchRoot root, GameFileIndex index, CancellationToken cancellationToken)
    {
        // Корень-архив: индексируем только его.
        if (File.Exists(root.Path.Root))
        {
            IndexContainer(root, index, OpenArchive(root.Path.Root), cancellationToken);
            return;
        }

        // Россыпь на диске. Она всегда считается контентом пользователя: Valve поставляет базу архивами.
        foreach (var file in EnumerateAssetFiles(root.Path.Root, maxDepth: 12))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relative = Path.GetRelativePath(root.Path.Root, file).Replace('\\', '/').ToLowerInvariant();
            var path = file;

            index.Add(
                relative,
                root.Path.Label,
                isStock: false,
                path,
                new FileInfo(path).Length,
                () => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024),
                identity: path);
        }

        // Архивы рядом с файлами: VPK базовой игры и GMA аддонов.
        foreach (var archive in root.Archives)
        {
            cancellationToken.ThrowIfCancellationRequested();

            IAssetArchive container;

            try
            {
                container = archive.Value;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                continue;
            }

            IndexContainer(root, index, container, cancellationToken);
        }
    }

    /// <summary>Индексирует содержимое одного архива (VPK или GMA).</summary>
    private static void IndexContainer(
        SearchRoot root,
        GameFileIndex index,
        IAssetArchive container,
        CancellationToken cancellationToken)
    {
        var label = root.ContainerLabel(container.FilePath);

        foreach (var entry in container.EnumerateEntries())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!IsAssetFile(entry.LogicalPath))
            {
                continue;
            }

            var key = entry.LogicalPath;
            var size = entry.Size;
            var archive = container;

            index.Add(
                key,
                label,
                root.Path.IsStock,
                container.FilePath,
                size,
                () => archive.OpenRead(key),
                identity: $"{container.FilePath}#{key}");
        }
    }

    /// <summary>Файлы с расширениями ассетов: остальное в индекс не нужно.</summary>
    private static readonly HashSet<string> AssetExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".vmt", ".vtf", ".mdl", ".vvd", ".vtx", ".phy", ".ani",
        ".wav", ".mp3", ".ogg", ".pcf", ".spr", ".ttf", ".otf",
    };

    private static bool IsAssetFile(string path)
        => AssetExtensions.Contains(Path.GetExtension(path));

    /// <summary>Обходит дерево и возвращает файлы ассетов, пропуская служебные каталоги.</summary>
    private static IEnumerable<string> EnumerateAssetFiles(string root, int maxDepth)
    {
        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "cache", "download", "bin", "console", "dumps", "logs",
            "soundcache", "lumps", ".git", "node_modules",
        };

        var queue = new Queue<(string Path, int Depth)>();
        queue.Enqueue((root, 0));

        while (queue.Count > 0)
        {
            var (current, depth) = queue.Dequeue();

            string[] files;

            try
            {
                files = Directory.GetFiles(current);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                continue;
            }

            foreach (var file in files)
            {
                if (IsAssetFile(file))
                {
                    yield return file;
                }
            }

            if (depth >= maxDepth)
            {
                continue;
            }

            string[] directories;

            try
            {
                directories = Directory.GetDirectories(current);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                continue;
            }

            foreach (var directory in directories)
            {
                if (!skipped.Contains(Path.GetFileName(directory)))
                {
                    queue.Enqueue((directory, depth + 1));
                }
            }
        }
    }

    /// <summary>Открывает архив, определяя формат по расширению.</summary>
    private static IAssetArchive OpenArchive(string filePath)
        => Path.GetExtension(filePath).Equals(".gma", StringComparison.OrdinalIgnoreCase)
            ? GmaArchive.Open(filePath)
            : VpkArchive.Open(filePath);

    /// <inheritdoc />
    public ResolvedAsset? Resolve(string logicalPath, string? preferredContainer = null)
    {
        if (string.IsNullOrWhiteSpace(logicalPath))
        {
            return null;
        }

        var key = logicalPath.Replace('\\', '/').TrimStart('/').ToLowerInvariant();

        // Сначала пробуем тот же контейнер, что и у основного файла: части одной модели
        // должны быть из одной версии, иначе движок отвергает модель по контрольной сумме.
        if (preferredContainer is not null
            && ResolveInContainer(key, preferredContainer) is { } sameContainer)
        {
            return sameContainer;
        }

        var exact = ResolveCore(key);

        if (exact is not null)
        {
            return exact;
        }

        return _searchByName ? ResolveByName(key) : null;
    }

    /// <summary>Ищет файл только в указанном контейнере.</summary>
    private ResolvedAsset? ResolveInContainer(string key, string containerLabel)
    {
        foreach (var root in _roots)
        {
            if (root.Path.Label.Equals(containerLabel, StringComparison.OrdinalIgnoreCase))
            {
                var loose = root.FindLooseFile(key);

                if (loose is not null)
                {
                    var size = new FileInfo(loose).Length;

                    return new ResolvedAsset(
                        key, loose, root.Path.Label, size, isStock: false,
                        () => new FileStream(loose, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024),
                        identity: loose);
                }
            }

            for (var i = 0; i < root.ArchivePaths.Length; i++)
            {
                var label = root.ContainerLabel(root.ArchivePaths[i]);

                if (!label.Equals(containerLabel, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                IAssetArchive container;

                try
                {
                    container = root.Archives[i].Value;
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                {
                    continue;
                }

                if (container.TryGetSize(key, out var size))
                {
                    return new ResolvedAsset(
                        key, container.FilePath, label, size, root.Path.IsStock,
                        () => container.OpenRead(key),
                        identity: $"{container.FilePath}#{key}");
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Запасной поиск по имени файла, когда точный путь не совпал.
    /// </summary>
    /// <remarks>
    /// Индекс строится при первом обращении, если его не построили заранее.
    /// Это тот же принцип, что поиск в проводнике: файл ищется по имени,
    /// а не по предполагаемому расположению каталогов.
    /// </remarks>
    private ResolvedAsset? ResolveByName(string key)
    {
        if (_index is null)
        {
            BuildIndex();
        }

        if (_index is null || !_index.TryFind(key, out var match, out var precision) || match is null)
        {
            return null;
        }

        var note = precision switch
        {
            IndexMatchPrecision.PathSuffix => "найден по концу пути",
            IndexMatchPrecision.DirectoryTail => "найден по каталогу",
            IndexMatchPrecision.FileNameAmbiguous => "найден по имени, есть другие варианты",
            _ => "найден по имени файла",
        };

        return new ResolvedAsset(
            key,
            match.PhysicalPath,
            match.Container,
            match.Size,
            match.IsStock,
            match.Open,
            note,
            match.RelativePath,
            match.Identity);
    }

    private ResolvedAsset? ResolveCore(string key)
    {
        foreach (var root in _roots)
        {
            var loose = root.FindLooseFile(key);
            if (loose is not null)
            {
                var size = new FileInfo(loose).Length;

                // Россыпь на диске — это контент, который положил пользователь, а не поставка Valve.
                return new ResolvedAsset(
                    key,
                    loose,
                    root.Path.Label,
                    size,
                    isStock: false,
                    () => new FileStream(loose, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024),
                    identity: loose);
            }

            foreach (var archive in root.Archives)
            {
                IAssetArchive container;

                try
                {
                    container = archive.Value;
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                {
                    // Битый архив не должен ронять поиск — просто пропускаем его.
                    continue;
                }

                if (!container.TryGetSize(key, out var size))
                {
                    continue;
                }

                var containerLabel = root.ContainerLabel(container.FilePath);

                return new ResolvedAsset(
                    key,
                    container.FilePath,
                    containerLabel,
                    size,
                    isStock: root.Path.IsStock,
                    () => container.OpenRead(key),
                    identity: $"{container.FilePath}#{key}");
            }
        }

        return null;
    }

    /// <inheritdoc />
    public bool IsStockContent(string logicalPath)
    {
        var resolved = Resolve(logicalPath);
        return resolved is { IsStock: true };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        lock (_gate)
        {
            foreach (var root in _roots)
            {
                root.Dispose();
            }

            _roots.Clear();
        }
    }

    /// <summary>Корень поиска: папка с архивами либо одиночный архив.</summary>
    private sealed class SearchRoot : IDisposable
    {
        public SearchRoot(GameSearchPath path)
        {
            Path = path;

            if (File.Exists(path.Root))
            {
                ArchivePaths = [path.Root];
                IsSingleArchive = true;
                return;
            }

            // VPK: оглавление лежит в *_dir.vpk, тома pak01_000.vpk подхватываются при чтении.
            // GMA: архив аддона мастерской.
            ArchivePaths = VpkArchive.FindArchives(path.Root)
                .Concat(GmaArchive.FindArchives(path.Root, maxDepth: 1))
                .ToArray();
        }

        public GameSearchPath Path { get; }

        /// <summary>Пути архивов. Нужны, чтобы узнать подпись контейнера до его открытия.</summary>
        public string[] ArchivePaths { get; }

        /// <summary>Ленивые обёртки над архивами: файл открывается при первом обращении.</summary>
        public Lazy<IAssetArchive>[] Archives
            => _archives ??= ArchivePaths
                .Select(static p => new Lazy<IAssetArchive>(() => OpenArchive(p)))
                .ToArray();

        private Lazy<IAssetArchive>[]? _archives;

        /// <summary>Ищет файл в россыпи. <c>File.Exists</c> на Windows не учитывает регистр — это и нужно.</summary>
        public string? FindLooseFile(string logicalPath)
        {
            if (File.Exists(Path.Root))
            {
                return null;
            }

            var candidate = System.IO.Path.Combine(
                Path.Root,
                logicalPath.Replace('/', System.IO.Path.DirectorySeparatorChar));

            return File.Exists(candidate) ? candidate : null;
        }

        /// <summary>
        /// Подпись контейнера для отчёта.
        /// </summary>
        /// <remarks>
        /// Для папки добавляется имя архива, а для одиночного архива — нет: подпись корня
        /// уже содержит имя файла, и без этого получалось «GMA: pack.gma/pack.gma».
        /// </remarks>
        public string ContainerLabel(string archivePath)
            => IsSingleArchive
                ? Path.Label
                : $"{Path.Label}/{System.IO.Path.GetFileName(archivePath)}";

        /// <summary>Корень задан одним файлом архива, а не папкой.</summary>
        public bool IsSingleArchive { get; private init; }

        /// <summary>Открывает архив, определяя формат по расширению.</summary>
        private static IAssetArchive OpenArchive(string filePath)
            => System.IO.Path.GetExtension(filePath).Equals(".gma", StringComparison.OrdinalIgnoreCase)
                ? GmaArchive.Open(filePath)
                : VpkArchive.Open(filePath);

        public void Dispose()
        {
            if (_archives is null)
            {
                return;
            }

            foreach (var archive in _archives)
            {
                if (archive.IsValueCreated)
                {
                    archive.Value.Dispose();
                }
            }
        }
    }
}
