using System.Globalization;
using ValveKeyValue;

namespace GModAssetPacker.Core.Resolvers;

/// <summary>
/// Строит список корней поиска по установленному Garry's Mod.
/// </summary>
/// <remarks>
/// <para>
/// Порядок повторяет то, как ищет файлы движок: сначала контент, который игрок поставил сам
/// (распакованные аддоны, архивы GMA, подписки мастерской), затем базовая игра и смонтированные
/// игры вроде HL2 и CS:S.
/// </para>
/// <para>
/// Корнем считается папка, внутри которой лежат каталоги ассетов (<c>materials</c>, <c>models</c>,
/// <c>sound</c> и прочие). Такие папки ищутся рекурсивно: аддоны часто распаковывают так, что
/// в <c>addons</c> попадает папка-контейнер, а внутри неё ещё несколько аддонов, и путь к ассету
/// оказывается глубже на один или два уровня.
/// </para>
/// </remarks>
public static class GameSearchPaths
{
    private const string GarrysModFolder = "garrysmod";

    /// <summary>Идентификатор Garry's Mod в мастерской Steam.</summary>
    private const string WorkshopAppId = "4000";

    /// <summary>Каталоги, наличие которых делает папку корнем поиска.</summary>
    private static readonly string[] AssetFolderNames =
    [
        "materials", "models", "sound", "particles", "sprites", "resource", "scenes",
    ];

    /// <summary>Игры, контент которых доступен в Garry's Mod.</summary>
    private static readonly string[] MountedGames = ["hl2", "hl2mp", "cstrike", "csgo", "tf"];

    /// <summary>Насколько глубоко заглядывать внутрь аддона в поисках каталогов ассетов.</summary>
    private const int MaxAddonDepth = 6;

    /// <summary>
    /// Строит корни поиска. Принимает как папку Garry's Mod (<c>…/GarrysMod</c>),
    /// так и папку мода (<c>…/GarrysMod/garrysmod</c>).
    /// </summary>
    public static IReadOnlyList<GameSearchPath> FromInstallRoot(string path)
    {
        var result = new List<GameSearchPath>();

        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return result;
        }

        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        var installRoot = Path.GetFileName(trimmed).Equals(GarrysModFolder, StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(trimmed)
            : trimmed;

        if (string.IsNullOrEmpty(installRoot) || !Directory.Exists(installRoot))
        {
            return result;
        }

        var modFolder = Path.Combine(installRoot, GarrysModFolder);
        if (!Directory.Exists(modFolder))
        {
            return result;
        }

        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? root, string label, bool isStock)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                return;
            }

            var isFile = File.Exists(root);
            if (!isFile && !Directory.Exists(root))
            {
                return;
            }

            var full = Path.GetFullPath(root);

            if (added.Add(full))
            {
                result.Add(new GameSearchPath(full, label, isStock));
            }
        }

        // 1. Распакованные аддоны: ищем корни ассетов рекурсивно.
        var addonsFolder = Path.Combine(modFolder, "addons");
        if (Directory.Exists(addonsFolder))
        {
            foreach (var addon in SafeDirectories(addonsFolder))
            {
                var name = Path.GetFileName(addon);

                foreach (var root in DiscoverAssetRoots(addon))
                {
                    Add(root, root.Equals(addon, StringComparison.OrdinalIgnoreCase)
                        ? $"addon: {name}"
                        : $"addon: {name}/{Path.GetRelativePath(addon, root).Replace('\\', '/')}", isStock: false);
                }
            }

            // Архивы GMA прямо в addons и внутри подпапок.
            foreach (var gma in GmaArchive.FindArchives(addonsFolder, maxDepth: 2))
            {
                Add(gma, $"GMA: {Path.GetFileName(gma)}", isStock: false);
            }
        }

        // 2. Подписки мастерской: steamapps/workshop/content/4000.
        foreach (var workshopRoot in FindWorkshopFolders(installRoot))
        {
            if (File.Exists(workshopRoot))
            {
                Add(workshopRoot, $"Workshop: {Path.GetFileName(workshopRoot)}", isStock: false);
                continue;
            }

            foreach (var addon in SafeDirectories(workshopRoot))
            {
                var name = Path.GetFileName(addon);

                foreach (var root in DiscoverAssetRoots(addon, maxDepth: 3))
                {
                    Add(root, root.Equals(addon, StringComparison.OrdinalIgnoreCase)
                        ? $"Workshop: {name}"
                        : $"Workshop: {name}/{Path.GetRelativePath(addon, root).Replace('\\', '/')}", isStock: false);
                }
            }

            foreach (var gma in GmaArchive.FindArchives(workshopRoot, maxDepth: 2))
            {
                Add(gma, $"Workshop GMA: {Path.GetFileName(gma)}", isStock: false);
            }
        }

        // 3. Кэш мастерской: старые сборки держат скачанные аддоны здесь.
        var cacheFolder = Path.Combine(modFolder, "cache", "workshop");
        foreach (var gma in GmaArchive.FindArchives(cacheFolder, maxDepth: 2))
        {
            Add(gma, $"Кэш мастерской: {Path.GetFileName(gma)}", isStock: false);
        }

        // 4. Дополнительные точки монтирования из cfg/mount.cfg.
        var mountedGames = new HashSet<string>(MountedGames, StringComparer.OrdinalIgnoreCase);

        foreach (var config in FindMountConfigs(installRoot, modFolder))
        {
            foreach (var (name, mountPath) in ReadMountConfig(config))
            {
                var resolved = Path.IsPathRooted(mountPath)
                    ? mountPath
                    : Path.Combine(installRoot, mountPath);

                // Смонтированная игра есть у любого, у кого она куплена; своя папка — нет.
                var isStock = mountedGames.Contains(name) || mountedGames.Contains(Path.GetFileName(resolved));
                Add(resolved, $"mount.cfg: {name}", isStock);
                mountedGames.Add(name);
            }
        }

        // 5. Базовая игра.
        Add(modFolder, GarrysModFolder, isStock: true);

        foreach (var game in mountedGames)
        {
            Add(Path.Combine(installRoot, game), game, isStock: true);
        }

        return result;
    }

    /// <summary>Находит папки, внутри которых лежат каталоги ассетов.</summary>
    /// <remarks>
    /// Обход в ширину до <paramref name="maxDepth"/> уровней. Найдя корень, внутрь самих каталогов
    /// ассетов не спускаемся: там лежат только файлы. Соседние подпапки при этом продолжают
    /// проверяться, иначе в контейнере с несколькими аддонами нашёлся бы только первый.
    /// </remarks>
    public static IEnumerable<string> DiscoverAssetRoots(string directory, int maxDepth = MaxAddonDepth)
    {
        if (!Directory.Exists(directory))
        {
            yield break;
        }

        var queue = new Queue<(string Path, int Depth)>();
        queue.Enqueue((directory, 0));

        while (queue.Count > 0)
        {
            var (current, depth) = queue.Dequeue();
            var isRoot = HasAssetFolder(current);

            if (isRoot)
            {
                yield return current;
            }

            if (depth >= maxDepth)
            {
                continue;
            }

            foreach (var sub in SafeDirectories(current))
            {
                // Внутрь materials/models/sound не спускаемся — там ассеты, а не другие аддоны.
                if (isRoot && IsAssetFolderName(Path.GetFileName(sub)))
                {
                    continue;
                }

                queue.Enqueue((sub, depth + 1));
            }
        }
    }

    private static bool HasAssetFolder(string directory)
    {
        foreach (var name in AssetFolderNames)
        {
            if (Directory.Exists(Path.Combine(directory, name)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAssetFolderName(string name)
        => AssetFolderNames.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Ищет каталоги мастерской рядом с установкой игры.</summary>
    private static IEnumerable<string> FindWorkshopFolders(string installRoot)
    {
        // …/steamapps/common/GarrysMod → …/steamapps
        var commonFolder = Directory.GetParent(installRoot)?.FullName;

        if (commonFolder is not null
            && Path.GetFileName(commonFolder).Equals("common", StringComparison.OrdinalIgnoreCase))
        {
            var steamApps = Directory.GetParent(commonFolder)?.FullName;

            if (steamApps is not null)
            {
                var content = Path.Combine(steamApps, "workshop", "content", WorkshopAppId);

                if (Directory.Exists(content))
                {
                    yield return content;
                }
            }
        }
    }

    /// <summary>Ищет файлы mount.cfg в моде и в корне установки.</summary>
    private static IEnumerable<string> FindMountConfigs(string installRoot, string modFolder)
    {
        foreach (var candidate in new[]
        {
            Path.Combine(modFolder, "cfg", "mount.cfg"),
            Path.Combine(installRoot, "cfg", "mount.cfg"),
            Path.Combine(installRoot, GarrysModFolder, "cfg", "mount.cfg"),
        })
        {
            if (File.Exists(candidate))
            {
                yield return candidate;
            }
        }
    }

    /// <summary>
    /// Читает точки монтирования из <c>mount.cfg</c>.
    /// </summary>
    /// <remarks>
    /// Файл в формате KeyValues: блок <c>mountcfg</c>, внутри пары «имя — путь».
    /// Значение может быть абсолютным или относительным корня установки.
    /// </remarks>
    public static IReadOnlyList<(string Name, string Path)> ReadMountConfig(string configPath)
    {
        var result = new List<(string, string)>();

        if (!File.Exists(configPath))
        {
            return result;
        }

        try
        {
            using var stream = File.OpenRead(configPath);
            var serializer = KVSerializer.Create(KVSerializationFormat.KeyValues1Text);
            var document = serializer.Deserialize(stream, KVSerializerOptions.DefaultOptions);

            foreach (var (key, child) in document.Root.Children)
            {
                if (string.IsNullOrWhiteSpace(key) || child.Count > 0)
                {
                    continue;
                }

                var value = child.ToString(CultureInfo.InvariantCulture).Trim();

                if (value.Length > 0)
                {
                    result.Add((key, value));
                }
            }
        }
        catch (Exception ex) when (ex is ValveKeyValue.KeyValueException or IOException or UnauthorizedAccessException)
        {
            // Битый mount.cfg не должен мешать поиску: остальные корни всё равно проверяются.
        }

        return result;
    }

    /// <summary>Перечисляет подпапки, не падая на отсутствии прав доступа.</summary>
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
}
