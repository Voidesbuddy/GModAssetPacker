using GModAssetPacker.Core.Filters;

namespace GModAssetPacker.Core.Resolvers;

/// <summary>Ищет файлы ассетов в установленной игре: сначала в папках, потом в VPK.</summary>
public interface IGamePathResolver : IGameContentProbe
{
    /// <summary>Корни поиска в порядке приоритета.</summary>
    IReadOnlyList<GameSearchPath> SearchPaths { get; }

    /// <summary>Сколько VPK-архивов доступно.</summary>
    int ArchiveCount { get; }

    /// <summary>Находит ассет по пути внутри игры. <see langword="null"/> — файла нет нигде.</summary>
    ResolvedAsset? Resolve(string logicalPath);
}

/// <summary>
/// Реализация поиска: обход корней в порядке приоритета, в каждом — сначала россыпь файлов, затем VPK.
/// </summary>
/// <remarks>
/// <para>
/// Порядок важен: движок берёт первый найденный файл, поэтому аддоны должны идти раньше
/// базовой игры. VPK открываются лениво — при первом обращении, иначе старт приложения
/// на большой установке Garry's Mod занимал бы секунды.
/// </para>
/// <para>
/// Стандартным контентом считается файл, найденный в VPK стандартного корня: Valve поставляет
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
            if (string.IsNullOrWhiteSpace(path.Root) || !Directory.Exists(path.Root))
            {
                continue;
            }

            _roots.Add(new SearchRoot(path));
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

    /// <summary>Загружает оглавления всех VPK заранее (нужно для отчёта «сколько архивов найдено»).</summary>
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

    /// <inheritdoc />
    public ResolvedAsset? Resolve(string logicalPath)
    {
        if (string.IsNullOrWhiteSpace(logicalPath))
        {
            return null;
        }

        // Резолвер вызывается из одного рабочего потока, поэтому блокировка нужна только
        // для безопасной инциализации ленивых VPK (см. <see cref="PreloadArchives"/>).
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
                VpkArchive vpk;
                try
                {
                    vpk = archive.Value;
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                {
                    // Битый VPK не должен ронять поиск — просто пропускаем его.
                    continue;
                }

                if (!vpk.TryGetEntry(key, out var entry))
                {
                    continue;
                }

                return new ResolvedAsset(
                    key,
                    vpk.FilePath,
                    $"{root.Path.Label}/{Path.GetFileName(vpk.FilePath)}",
                    entry.Size,
                    isStock: root.Path.IsStock,
                    () => vpk.OpenRead(key));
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

    /// <summary>Корень поиска вместе с лениво загружаемыми VPK.</summary>
    private sealed class SearchRoot : IDisposable
    {
        private readonly List<string> _archivePaths;

        public SearchRoot(GameSearchPath path)
        {
            Path = path;

            // Оглавление VPK лежит в *_dir.vpk; тома pak01_000.vpk подхватываются при чтении.
            _archivePaths = VpkArchive.FindArchives(path.Root).ToList();
            Archives = _archivePaths.Select(static p => new Lazy<VpkArchive>(() => VpkArchive.Open(p))).ToArray();
        }

        public GameSearchPath Path { get; }

        /// <summary>Ленивые обёртки над VPK: архив открывается при первом обращении.</summary>
        public Lazy<VpkArchive>[] Archives { get; }

        /// <summary>Ищет файл в россыпи. <c>File.Exists</c> на Windows не учитывает регистр — это и нужно.</summary>
        public string? FindLooseFile(string logicalPath)
        {
            var candidate = System.IO.Path.Combine(
                Path.Root,
                logicalPath.Replace('/', System.IO.Path.DirectorySeparatorChar));

            return File.Exists(candidate) ? candidate : null;
        }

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