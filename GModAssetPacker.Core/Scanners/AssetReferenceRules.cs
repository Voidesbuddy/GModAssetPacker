using GModAssetPacker.Core.Models;

namespace GModAssetPacker.Core.Scanners;

/// <summary>
/// Правила «класс сущности + имя ключа → тип ассета».
/// </summary>
/// <remarks>
/// Логика разбора VMF/BSP держится на этой таблице: сканер просто обходит дерево KeyValues,
/// а решение «здесь лежит путь к ассету» принимает <see cref="Resolve"/>.
/// Так проще добавлять новые сущности — правится одна таблица, а не код обхода.
/// </remarks>
public static class AssetReferenceRules
{
    /// <summary>
    /// Ключи, которые содержат путь к ассету в любом классе сущности или узле VMF.
    /// </summary>
    /// <remarks>
    /// Здесь нет неоднозначных имён (например <c>message</c>): у <c>env_message</c> это текст,
    /// а у <c>ambient_generic</c> — звук, поэтому такие ключи описаны в <see cref="EntityKeys"/>.
    /// </remarks>
    private static readonly Dictionary<string, AssetType> UniversalKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["material"] = AssetType.Material,
        ["materialname"] = AssetType.Material,
        ["texture"] = AssetType.Material,
        ["ropematerial"] = AssetType.Material,
        ["detailmaterial"] = AssetType.Material,
        ["model"] = AssetType.Model,
        ["effect_name"] = AssetType.Particle,
    };

    /// <summary>Ключи, которые означают ассет только у конкретного класса сущности.</summary>
    private static readonly Dictionary<(string ClassName, string Key), AssetType> EntityKeys =
        new(new ClassKeyComparer())
        {
            [("ambient_generic", "message")] = AssetType.Sound,
            [("ambient_generic", "sound")] = AssetType.Sound,
            [("env_microphone", "sound")] = AssetType.Sound,
            [("func_smokevolume", "material")] = AssetType.Material,
            [("env_sprite", "model")] = AssetType.Sprite,
            [("env_sprite_oriented", "model")] = AssetType.Sprite,
            [("env_beam", "texture")] = AssetType.Material,
            [("env_laser", "texture")] = AssetType.Material,
            [("env_quadro", "texture")] = AssetType.Material,
        };

    /// <summary>Классы, у которых ключ <c>message</c> — это текст, а не звук (чтобы не искать файлы зря).</summary>
    private static readonly HashSet<string> TextMessageClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "env_message", "env_hudhint", "game_text", "logic_auto", "point_servercommand", "env_instructor_hint",
    };

    /// <summary>
    /// Определяет тип ассета по классу и ключу. <see langword="null"/> — значение не является путём к ассету.
    /// </summary>
    /// <param name="className">Класс сущности; для узлов браша — <see langword="null"/>.</param>
    /// <param name="key">Имя ключа.</param>
    /// <param name="value">Значение ключа (нужно, чтобы отличить модель от спрайта по расширению).</param>
    public static AssetType? Resolve(string? className, string key, string? value)
    {
        if (EntityKeys.TryGetValue((className ?? string.Empty, key), out var entityType))
        {
            return entityType;
        }

        if (className is not null && TextMessageClasses.Contains(className)
            && key.Equals("message", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!UniversalKeys.TryGetValue(key, out var type))
        {
            return null;
        }

        // Спрайты описываются тем же ключом model, что и модели.
        if (type == AssetType.Model && value is not null && value.TrimEnd().EndsWith(".spr", StringComparison.OrdinalIgnoreCase))
        {
            return AssetType.Sprite;
        }

        return type;
    }

    /// <summary>Сравнение пар «класс + ключ» без учёта регистра: Source регистронезависим.</summary>
    private sealed class ClassKeyComparer : IEqualityComparer<(string ClassName, string Key)>
    {
        public bool Equals((string ClassName, string Key) x, (string ClassName, string Key) y)
            => string.Equals(x.ClassName, y.ClassName, StringComparison.OrdinalIgnoreCase)
               && string.Equals(x.Key, y.Key, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string ClassName, string Key) obj)
            => HashCode.Combine(
                obj.ClassName?.ToLowerInvariant() ?? string.Empty,
                obj.Key?.ToLowerInvariant() ?? string.Empty);
    }
}
