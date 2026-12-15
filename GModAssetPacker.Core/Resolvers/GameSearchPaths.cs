using System.Globalization;
using ValveKeyValue;

namespace GModAssetPacker.Core.Resolvers;

/// <summary>Итог определения мест поиска вместе с пояснениями для пользователя.</summary>
/// <param name="Paths">Найденные места поиска в порядке приоритета.</param>
/// <param name="Notes">Что проверено и что не найдено — показывается в интерфейсе.</param>
/// <param name="Warnings">То, на что пользователю стоит обратить внимание.</param>
public readonly record struct SearchPathDiscovery(
    IReadOnlyList<GameSearchPath> Paths,
    IReadOnlyList<string> Notes,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Строит список корней поиска по установленному Garry's Mod.
/// </summary>
/// <remarks>
/// <para>
/// Порядок повторяет то, как ищет файлы движок: сначала контент, который игрок поставил сам
/// (распакованные аддоны, архивы GMA, подписки мастерской, точки монтирования из <c>mount.cfg</c>),
/// затем <c>garrysmod</c> с его VPK и смонтированные игры вроде HL2 и CS:S.
/// </para>
/// <para>
/// Корнем считается папка, внутри которой лежат каталоги ассетов (<c>materials</c>, <c>models</c>,
/// <c>sound</c> и прочие). Такие папки ищутся рекурсивно: аддоны часто распаковывают так, что
/// в <c>addons</c> попадает папка-контейнер, а внутри неё ещё несколько аддонов.
/// </para>
/// </remarks>
public static class GameSearchPaths
{
    private const string GarrysModFolder = "garrysmod";
    private const string AddonsFolder = "addons";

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

    /// <summary>Строит корни поиска без пояснений.</summary>
    public static IReadOnlyList<GameSearchPath> FromInstallRoot(string path, IEnumerable<string>? extraFolders = null)
        => Discover(path, extraFolders).Paths;

    /// <summary>
    /// Строит корни поиска и поясняет, что было проверено.
    /// </summary>
    /// <param name="path">Что выбрал пользователь: корень установки, папка мода, папка аддонов
    /// или произвольная папка с контентом.</param>
    /// <param name="extraFolders">Папки, указанные вручную; проверяются в первую очередь.</param>
    public static SearchPathDiscovery Discover(string path, IEnumerable<string>? extraFolders = null)
    {
        var result = new List<GameSearchPath>();
        var notes = new List<string>();
        var warnings = new List<string>();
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

        // 0. Папки, указанные вручную: они важнее всего, потому что пользователь знает, где контент.
        foreach (var extra in extraFolders ?? [])
        {
            if (string.IsNullOrWhiteSpace(extra))
            {
                continue;
            }

            if (!Directory.Exists(extra))
            {
                notes.Add($"Указанная папка не найдена: {extra}");
                continue;
            }

            var roots = DiscoverAssetRoots(extra).ToList();

            if (roots.Count == 0)
            {
                // В папке нет стандартных каталогов ассетов, но файлы могут лежать и без них:
                // индексируем папку целиком, поиск по имени всё равно найдёт нужное.
                Add(extra, $"вручную: {Path.GetFileName(extra)}", isStock: false);
                continue;
            }

            foreach (var root in roots)
            {
                Add(root, root.Equals(extra, StringComparison.OrdinalIgnoreCase)
                    ? $"вручную: {Path.GetFileName(root)}"
                    : $"вручную: {Path.GetFileName(extra)}/{Path.GetRelativePath(extra, root).Replace('\\', '/')}",
                    isStock: false);
            }
        }

        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                notes.Add($"Папка не найдена: {path}");
            }

            return new SearchPathDiscovery(result, notes, warnings);
        }

        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var (installRoot, modFolder, addonsFolder) = ResolveLayout(trimmed);

        // В Steam может быть несколько библиотек, и Garry's Mod установлен не в одной.
        // Если в выбранной установке аддонов нет, ищем их в соседних, иначе программа
        // будет искать контент не там, где он лежит.
        var installations = FindGarrysModInstallations(installRoot, modFolder);
        var others = installations
            .Where(installation => !installation.Equals(installRoot, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (others.Count > 0)
        {
            notes.Add($"Другие установки Garry's Mod: {string.Join(", ", others)}");
        }

        // 1. Распакованные аддоны: своя установка плюс соседние.
        var addonCount = 0;
        var checkedAddonsPaths = new List<string>();
        var addonsFromOtherInstall = new List<string>();

        var locations = new List<(string Folder, bool FromOtherInstall)>();
        foreach (var candidate in Candidates(addonsFolder, modFolder, installRoot))
        {
            locations.Add((candidate, false));
        }

        foreach (var installation in others)
        {
            locations.Add((Path.Combine(installation, GarrysModFolder, AddonsFolder), true));
            locations.Add((Path.Combine(installation, AddonsFolder), true));
        }

        foreach (var (candidate, fromOther) in locations)
        {
            checkedAddonsPaths.Add(candidate);

            if (!Directory.Exists(candidate))
            {
                continue;
            }

            var foundHere = 0;

            foreach (var addon in SafeDirectories(candidate))
            {
                var name = Path.GetFileName(addon);

                foreach (var root in DiscoverAssetRoots(addon))
                {
                    var label = root.Equals(addon, StringComparison.OrdinalIgnoreCase)
                        ? $"addon: {name}"
                        : $"addon: {name}/{Path.GetRelativePath(addon, root).Replace('\\', '/')}";

                    var before = result.Count;
                    Add(root, label, isStock: false);

                    if (result.Count > before)
                    {
                        foundHere++;
                    }
                }
            }

            foreach (var gma in GmaArchive.FindArchives(candidate, maxDepth: 2))
            {
                var before = result.Count;
                Add(gma, $"GMA: {Path.GetFileName(gma)}", isStock: false);

                if (result.Count > before)
                {
                    foundHere++;
                }
            }

            addonCount += foundHere;

            if (foundHere > 0 && fromOther)
            {
                addonsFromOtherInstall.Add(candidate);
            }
        }

        if (addonCount == 0)
        {
            notes.Add($"Аддоны не найдены. Проверены пути: {string.Join(", ", checkedAddonsPaths)}");
            warnings.Add("Аддоны не найдены ни в одной установке Garry's Mod. Проверьте, что указана папка "
                         + "с игрой, где лежит garrysmod\\addons, или добавьте папку вручную.");
        }
        else
        {
            notes.Add($"Аддоны: найдено мест с контентом — {addonCount}.");

            if (addonsFromOtherInstall.Count > 0)
            {
                warnings.Add("Аддоны взяты из другой установки Garry's Mod, а не из выбранной: "
                             + string.Join(", ", addonsFromOtherInstall)
                             + ". Убедитесь, что выбрана нужная папка игры.");
            }
        }

        // 2. Папка, которую выбрал пользователь.
        if (modFolder is null)
        {
            // Это не установка игры, а произвольная папка с контентом: берём её целиком.
            // Файлы могут лежать без каталогов materials/models, поэтому ищем в том числе по имени.
            Add(trimmed, $"выбранная папка: {Path.GetFileName(trimmed)}", isStock: false);
        }
        else if (DiscoverAssetRoots(trimmed, maxDepth: 2).Any(r => r.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            Add(trimmed, $"выбранная папка: {Path.GetFileName(trimmed)}", isStock: false);
        }

        // 3. Подписки мастерской — во всех найденных установках, а не только в выбранной.
        //    Библиотек Steam может быть несколько, и мастерская лежит в каждой своя.
        var workshopRoots = installations
            .SelectMany(FindWorkshopFolders)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (workshopRoots.Count == 0 && installRoot is not null)
        {
            notes.Add("Мастерская не найдена: папка steamapps\\workshop\\content\\4000 отсутствует рядом с установкой игры.");
        }

        foreach (var workshopRoot in workshopRoots)
        {
            var workshopCount = 0;

            foreach (var addon in SafeDirectories(workshopRoot))
            {
                var name = Path.GetFileName(addon);

                foreach (var root in DiscoverAssetRoots(addon, maxDepth: 3))
                {
                    var before = result.Count;
                    Add(root, $"Workshop: {name}", isStock: false);

                    if (result.Count > before)
                    {
                        workshopCount++;
                    }
                }
            }

            foreach (var gma in GmaArchive.FindArchives(workshopRoot, maxDepth: 2))
            {
                var before = result.Count;
                Add(gma, $"Workshop GMA: {Path.GetFileName(gma)}", isStock: false);

                if (result.Count > before)
                {
                    workshopCount++;
                }
            }

            notes.Add(workshopCount > 0
                ? $"Мастерская {workshopRoot}: найдено аддонов — {workshopCount}."
                : $"Мастерская найдена, но контента в ней нет: {workshopRoot}");
        }

        // 4. Кэш мастерской — тоже во всех установках.
        foreach (var installation in installations)
        {
            var cache = Path.Combine(installation, GarrysModFolder, "cache", "workshop");

            foreach (var gma in GmaArchive.FindArchives(cache, maxDepth: 2))
            {
                Add(gma, $"Кэш мастерской: {Path.GetFileName(gma)}", isStock: false);
            }
        }

        // 5. Точки монтирования из mount.cfg — из своей установки и из соседних:
        //    в них часто и перечислены папки аддонов.
        var mountedGames = new HashSet<string>(MountedGames, StringComparer.OrdinalIgnoreCase);
        var mountCount = 0;

        var mountConfigs = new List<string>();

        foreach (var installation in installations)
        {
            mountConfigs.AddRange(FindMountConfigs(installation, Path.Combine(installation, GarrysModFolder)));
        }

        mountConfigs.AddRange(FindMountConfigs(installRoot, modFolder));

        foreach (var config in mountConfigs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            notes.Add($"mount.cfg: читается {config}");

            foreach (var (name, mountPath) in ReadMountConfig(config))
            {
                var resolved = Path.IsPathRooted(mountPath)
                    ? mountPath
                    : Path.Combine(installRoot ?? modFolder ?? ".", mountPath);

                // Смонтированная игра есть у любого, у кого она куплена; своя папка — нет.
                var isStock = mountedGames.Contains(name) || mountedGames.Contains(Path.GetFileName(resolved));
                var exists = Directory.Exists(resolved) || File.Exists(resolved);

                var before = result.Count;
                Add(resolved, $"mount.cfg: {name}", isStock);

                if (result.Count > before)
                {
                    mountCount++;
                }
                else if (!exists)
                {
                    notes.Add($"mount.cfg: путь не найден — {name} → {resolved}");
                }

                // Имя запоминаем в любом случае: по нему потом ищется папка игры с тем же названием.
                if (exists)
                {
                    mountedGames.Add(name);
                }
            }
        }

        if (mountCount == 0)
        {
            notes.Add("mount.cfg: точек монтирования не найдено.");
        }

        // 6. Базовая игра.
        if (modFolder is not null)
        {
            Add(modFolder, GarrysModFolder, isStock: true);
        }
        else
        {
            warnings.Add($"Папка {GarrysModFolder} не найдена в «{trimmed}». Укажите папку Garry's Mod "
                         + "или добавьте папку с аддонами вручную.");
        }

        foreach (var installation in installations)
        {
            if (installation.Equals(installRoot, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Add(Path.Combine(installation, GarrysModFolder), $"{GarrysModFolder} ({installation})", isStock: true);
        }

        // Смонтированные игры лежат в своих библиотеках: cstrike и hl2 из другой библиотеки
        // тоже должны попасть в поиск, иначе их контент будет считаться потерянным.
        foreach (var game in mountedGames)
        {
            foreach (var installation in installations)
            {
                Add(Path.Combine(installation, game), $"{game} ({installation})", isStock: true);
            }

            Add(Path.Combine(installRoot ?? trimmed, game), game, isStock: true);
        }

        notes.Add($"Всего мест поиска: {result.Count}.");

        return new SearchPathDiscovery(result, notes, warnings);
    }

    /// <summary>
    /// Определяет, что именно выбрал пользователь, и куда смотреть.
    /// </summary>
    /// <returns>Корень установки, папка мода и папка аддонов — что удалось определить.</returns>
    private static (string? InstallRoot, string? ModFolder, string? AddonsFolder) ResolveLayout(string selected)
    {
        var name = Path.GetFileName(selected);

        // Указали папку аддонов напрямую: …/garrysmod/addons.
        if (name.Equals(AddonsFolder, StringComparison.OrdinalIgnoreCase))
        {
            var mod = Path.GetDirectoryName(selected);
            return (mod is null ? null : Path.GetDirectoryName(mod), mod, selected);
        }

        // Указали папку мода: …/garrysmod.
        if (name.Equals(GarrysModFolder, StringComparison.OrdinalIgnoreCase))
        {
            return (Path.GetDirectoryName(selected), selected, Path.Combine(selected, AddonsFolder));
        }

        // Указали корень установки: …/GarrysMod.
        var modFolder = Path.Combine(selected, GarrysModFolder);

        if (Directory.Exists(modFolder))
        {
            return (selected, modFolder, Path.Combine(modFolder, AddonsFolder));
        }

        // Что-то другое: считаем это возможным корнем контента.
        return (selected, null, null);
    }

    /// <summary>Возможные места, где лежит папка addons.</summary>
    private static IEnumerable<string> Candidates(string? addonsFolder, string? modFolder, string? installRoot)
    {
        if (addonsFolder is not null)
        {
            yield return addonsFolder;
        }

        if (modFolder is not null)
        {
            yield return Path.Combine(modFolder, AddonsFolder);
        }

        if (installRoot is not null)
        {
            yield return Path.Combine(installRoot, AddonsFolder);
        }
    }

    /// <summary>
    /// Ищет все установки Garry's Mod, известные Steam.
    /// </summary>
    /// <remarks>
    /// Steam хранит список библиотек в <c>steamapps/libraryfolders.vdf</c>. Игра может стоять
    /// не в той библиотеке, которую выбрал пользователь, и тогда аддонов в выбранной папке
    /// просто нет — их нужно искать в соседней.
    /// </remarks>
    private static List<string> FindGarrysModInstallations(string? installRoot, string? modFolder)
    {
        var installations = new List<string>();

        void Add(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate) || !Directory.Exists(candidate))
            {
                return;
            }

            var full = Path.GetFullPath(candidate);

            if (!installations.Contains(full, StringComparer.OrdinalIgnoreCase))
            {
                installations.Add(full);
            }
        }

        Add(installRoot);

        if (modFolder is not null)
        {
            Add(Path.GetDirectoryName(modFolder));
        }

        foreach (var library in FindSteamLibraries(installRoot ?? modFolder))
        {
            Add(Path.Combine(library, "steamapps", "common", "GarrysMod"));
        }

        return installations;
    }

    /// <summary>Возвращает корни библиотек Steam, включая саму установку.</summary>
    private static List<string> FindSteamLibraries(string? anyPath)
    {
        var libraries = new List<string>();

        if (string.IsNullOrWhiteSpace(anyPath))
        {
            return libraries;
        }

        // Поднимаемся к steamapps: …/steamapps/common/GarrysMod[/garrysmod].
        var current = new DirectoryInfo(anyPath);

        while (current is not null
               && !current.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase)
               && current.Parent is not null)
        {
            current = current.Parent;
        }

        if (current is null || !current.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase))
        {
            return libraries;
        }

        var steamRoot = current.Parent?.FullName;

        if (steamRoot is not null)
        {
            libraries.Add(steamRoot);
        }

        foreach (var library in ReadLibraryFolders(Path.Combine(current.FullName, "libraryfolders.vdf")))
        {
            if (!libraries.Contains(library, StringComparer.OrdinalIgnoreCase))
            {
                libraries.Add(library);
            }
        }

        return libraries;
    }

    /// <summary>
    /// Читает <c>libraryfolders.vdf</c> и возвращает пути библиотек.
    /// </summary>
    /// <remarks>
    /// Формат менялся: в новых версиях Steam это блоки с ключом <c>path</c>, в старых —
    /// пары «номер — путь». Поддерживаются оба варианта.
    /// </remarks>
    public static IReadOnlyList<string> ReadLibraryFolders(string configPath)
    {
        var result = new List<string>();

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
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                string? path;

                if (child.Count > 0)
                {
                    path = child.TryGetValue("path", out var pathValue) && pathValue is not null
                        ? pathValue.ToString(CultureInfo.InvariantCulture)
                        : null;
                }
                else
                {
                    path = child.ToString(CultureInfo.InvariantCulture);
                }

                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                // В VDF обратные слэши экранированы, а библиотека при разборе их не снимает.
                var normalized = NormalizePath(path);

                if (normalized.Length > 0 && !result.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(normalized);
                }
            }
        }
        catch (Exception ex) when (ex is KeyValueException or IOException or UnauthorizedAccessException)
        {
            // Битый файл библиотек не должен мешать поиску.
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
    private static IEnumerable<string> FindMountConfigs(string? installRoot, string? modFolder)
    {
        var candidates = new List<string>();

        if (modFolder is not null)
        {
            candidates.Add(Path.Combine(modFolder, "cfg", "mount.cfg"));
        }

        if (installRoot is not null)
        {
            candidates.Add(Path.Combine(installRoot, "cfg", "mount.cfg"));
            candidates.Add(Path.Combine(installRoot, GarrysModFolder, "cfg", "mount.cfg"));
        }

        return candidates.Where(File.Exists);
    }

    /// <summary>
    /// Читает точки монтирования из <c>mount.cfg</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Файл в формате KeyValues: блок <c>mountcfg</c>, внутри пары «имя — путь».
    /// Значение может быть абсолютным или относительным корня установки.
    /// </para>
    /// <para>
    /// Обратные слэши в VDF принято экранировать (<c>C:\\Games\\GMod</c>), а разборщик
    /// экранирование не снимает. Без нормализации путь превращается в несуществующий,
    /// поэтому папки из <c>mount.cfg</c> не находились.
    /// </para>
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

                var value = NormalizePath(child.ToString(CultureInfo.InvariantCulture));

                if (value.Length > 0)
                {
                    result.Add((key, value));
                }
            }
        }
        catch (Exception ex) when (ex is KeyValueException or IOException or UnauthorizedAccessException)
        {
            // Битый mount.cfg не должен мешать поиску: остальные корни всё равно проверяются.
        }

        return result;
    }

    /// <summary>Снимает экранирование обратных слэшей и лишние кавычки из значения VDF.</summary>
    private static string NormalizePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return value
            .Trim()
            .Trim('"')
            .Replace("\\\\", "\\")
            .TrimEnd('\\');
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
