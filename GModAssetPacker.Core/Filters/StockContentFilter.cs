using GModAssetPacker.Core.Models;

namespace GModAssetPacker.Core.Filters;

/// <summary>Фильтр по типам ассетов, которые пользователь хочет упаковывать.</summary>
/// <remarks>
/// Текстуры идут в комплекте с материалами: <c>.vmt</c> без <c>.vtf</c> в игре не работает,
/// поэтому включение материалов автоматически включает текстуры.
/// </remarks>
public sealed class AssetTypeFilter : IAssetFilter
{
    private readonly HashSet<AssetType> _enabled;

    /// <summary>Создаёт фильтр по явному набору разрешённых типов.</summary>
    public AssetTypeFilter(IEnumerable<AssetType> enabledTypes)
    {
        ArgumentNullException.ThrowIfNull(enabledTypes);
        _enabled = [.. enabledTypes];
    }

    /// <summary>Создаёт фильтр по «человеческим» флажкам из интерфейса.</summary>
    public static AssetTypeFilter FromFlags(bool includeMaterials, bool includeModels, bool includeSounds)
    {
        var types = new List<AssetType> { AssetType.Particle, AssetType.Sprite, AssetType.Font };

        if (includeMaterials)
        {
            types.Add(AssetType.Material);
            types.Add(AssetType.Texture);
        }

        if (includeModels)
        {
            types.Add(AssetType.Model);
        }

        if (includeSounds)
        {
            types.Add(AssetType.Sound);
        }

        return new AssetTypeFilter(types);
    }

    /// <inheritdoc />
    public string ExclusionReason => "тип ассета отключён в фильтрах";

    /// <inheritdoc />
    public bool ShouldInclude(AssetItem asset) => _enabled.Contains(asset.Type);
}

/// <summary>
/// Отсеивает стандартный контент игры: то, что уже есть у любого игрока.
/// </summary>
/// <remarks>
/// <para>
/// Основной признак — результат поиска: если файл найден только в VPK базовой игры,
/// упаковывать его не нужно. Этот путь точный и не требует списков исключений.
/// </para>
/// <para>
/// Дополнительно отсекаются каталоги, которые есть в любом Source-проекте
/// (<c>materials/tools/</c>, <c>materials/dev/</c>): они не зависят от установленной игры
/// и позволяют отфильтровать мусор даже без указанного пути к Garry's Mod.
/// </para>
/// </remarks>
public sealed class StockContentFilter : IAssetFilter
{
    /// <summary>Пути, которые стандартны в любом проекте Source.</summary>
    private static readonly string[] UniversalStockPrefixes =
    [
        "materials/tools/",
        "materials/dev/",
        "materials/debug/",
        "materials/editor/",
        "materials/engine/",
    ];

    private readonly bool _excludeStock;
    private readonly IGameContentProbe? _probe;

    /// <summary>Создаёт фильтр.</summary>
    /// <param name="excludeStock">Исключать ли стандартный контент.</param>
    /// <param name="probe">Источник знаний о том, что лежит в игре (обычно <c>IGamePathResolver</c>).</param>
    public StockContentFilter(bool excludeStock, IGameContentProbe? probe = null)
    {
        _excludeStock = excludeStock;
        _probe = probe;
    }

    /// <inheritdoc />
    public string ExclusionReason => "стандартный контент игры";

    /// <inheritdoc />
    public bool ShouldInclude(AssetItem asset)
    {
        if (!_excludeStock)
        {
            return true;
        }

        // Уже известно из поиска файлов — не тратим время повторно.
        if (asset.Status == AssetStatus.Stock)
        {
            return false;
        }

        if (IsUniversalStockPath(asset.LogicalPath))
        {
            return false;
        }

        return _probe?.IsStockContent(asset.LogicalPath) != true;
    }

    /// <summary>Лежит ли путь в каталоге, который стандартен для любого Source-проекта.</summary>
    public static bool IsUniversalStockPath(string logicalPath)
    {
        if (string.IsNullOrEmpty(logicalPath))
        {
            return false;
        }

        foreach (var prefix in UniversalStockPrefixes)
        {
            if (logicalPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Минимальный запрос «есть ли такой файл в стандартном контенте».</summary>
/// <remarks>
/// Отдельный интерфейс, чтобы фильтр не зависел от конкретного <see cref="Resolvers.GamePathResolver"/>
/// и мог тестироваться без установленной игры.
/// </remarks>
public interface IGameContentProbe
{
    /// <summary>Есть ли файл в стандартном контенте игры.</summary>
    bool IsStockContent(string logicalPath);
}