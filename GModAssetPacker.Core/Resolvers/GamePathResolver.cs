using GModAssetPacker.Core.Filters;

namespace GModAssetPacker.Core.Resolvers;

/// <summary>Ищет файлы ассетов в установленной игре: сначала в папках, потом в архивах.</summary>
public interface IGamePathResolver : IGameContentProbe
{
    /// <summary>Корни поиска в порядке приоритета.</summary>
    IReadOnlyList<GameSearchPath> SearchPaths { get; }

    /// <summary>Сколько архивов доступно (VPK и GMA).</summary>
    int ArchiveCount { get; }

    /// <summary>Находит ассет по пути внутри игры. <see langword="null"/> — файла нет нигде.</summary>
    ResolvedAsset? Resolve(string logicalPath);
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
    private bool _disposed;

    /// <summary>Создаёт резолвер по списку корней поиска.</summary>
    /// <param name="searchPaths">Корни в порядке приоритета; пустые и несуществующие пропускаются.</param>
    public GamePathResolver(IEnumerable<GameSearchPath> searchPaths)
    {
        ArgumentNullException.ThrowIfNull(searchPaths);

        foreach (var path in searchPaths)
        {
            var exists = Directory.Exists(path.Root) || File.Exists(path.Root);

            if (!string.IsNullOrWhiteSpace(path.Root) && exists)
            {
                _roots.Add(new SearchRoot(path));
            }
        }
    }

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

    /// <inheritdoc />
    public ResolvedAsset? Resolve(string logicalPath)
    {
        if (string.IsNullOrWhiteSpace(logicalPath))
        {
            return null;
        }

        var key = logicalPath.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        return ResolveCore(key);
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
                    () => new FileStream(loose, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024));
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

                var containerLabel = $"{root.Path.Label}/{Path.GetFileName(container.FilePath)}";

                return new ResolvedAsset(
                    key,
                    container.FilePath,
                    containerLabel,
                    size,
                    isStock: root.Path.IsStock,
                    () => container.OpenRead(key));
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
                var file = path.Root;
                Archives = [new Lazy<IAssetArchive>(() => OpenArchive(file))];
                return;
            }

            // VPK: оглавление лежит в *_dir.vpk, тома pak01_000.vpk подхватываются при чтении.
            // GMA: архив аддона мастерской.
            Archives = VpkArchive.FindArchives(path.Root)
                .Select(static p => new Lazy<IAssetArchive>(() => VpkArchive.Open(p)))
                .Concat(GmaArchive.FindArchives(path.Root, maxDepth: 1)
                    .Select(static p => new Lazy<IAssetArchive>(() => GmaArchive.Open(p))))
                .ToArray();
        }

        public GameSearchPath Path { get; }

        /// <summary>Ленивые обёртки над архивами: файл открывается при первом обращении.</summary>
        public Lazy<IAssetArchive>[] Archives { get; }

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

        /// <summary>Открывает архив, определяя формат по расширению.</summary>
        private static IAssetArchive OpenArchive(string filePath)
            => System.IO.Path.GetExtension(filePath).Equals(".gma", StringComparison.OrdinalIgnoreCase)
                ? GmaArchive.Open(filePath)
                : VpkArchive.Open(filePath);

        public void Dispose()
        {
            foreach (var archive in Archives)
            {
                if (archive.IsValueCreated)
                {
                    archive.Value.Dispose();
                }
            }
        }
    }
}
