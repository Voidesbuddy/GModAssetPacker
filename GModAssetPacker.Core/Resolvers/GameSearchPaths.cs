namespace GModAssetPacker.Core.Resolvers;

/// <summary>
/// Строит список корней поиска по установленному Garry's Mod.
/// </summary>
/// <remarks>
/// Порядок повторяет то, как ищет файлы сам движок: сначала аддоны, затем <c>garrysmod</c>,
/// затем игры, контент которых GMod монтирует (<c>hl2</c>, <c>hl2mp</c>, <c>cstrike</c>, <c>csgo</c>).
/// Аддоны не считаются стандартным контентом — это то, что маппер и должен упаковать.
/// </remarks>
public static class GameSearchPaths
{
    private const string GarrysModFolder = "garrysmod";

    /// <summary>Игры, контент которых доступен в Garry's Mod.</summary>
    private static readonly string[] MountedGames = ["hl2", "hl2mp", "cstrike", "csgo", "tf"];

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

        var installRoot = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            .Equals(GarrysModFolder, StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                : path;

        if (string.IsNullOrEmpty(installRoot) || !Directory.Exists(installRoot))
        {
            return result;
        }

        var modFolder = Path.Combine(installRoot, GarrysModFolder);
        if (Directory.Exists(modFolder))
        {
            // Аддоны идут первыми: их контент перекрывает базовый.
            var addonsFolder = Path.Combine(modFolder, "addons");
            if (Directory.Exists(addonsFolder))
            {
                foreach (var addon in Directory.EnumerateDirectories(addonsFolder).OrderBy(static d => d, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(new GameSearchPath(addon, $"addon: {Path.GetFileName(addon)}", IsStock: false));
                }
            }

            result.Add(new GameSearchPath(modFolder, GarrysModFolder, IsStock: true));
        }

        foreach (var game in MountedGames)
        {
            var gameFolder = Path.Combine(installRoot, game);
            if (Directory.Exists(gameFolder))
            {
                result.Add(new GameSearchPath(gameFolder, game, IsStock: true));
            }
        }

        return result;
    }
}