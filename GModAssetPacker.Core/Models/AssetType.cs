namespace GModAssetPacker.Core.Models;

/// <summary>Категория ассета Source Engine.</summary>
public enum AssetType
{
    /// <summary>Тип ещё не определён.</summary>
    Unknown = 0,

    /// <summary>Материал — <c>.vmt</c> (описывает, какие текстуры использовать).</summary>
    Material = 1,

    /// <summary>Текстура — <c>.vtf</c>.</summary>
    Texture = 2,

    /// <summary>Модель — <c>.mdl</c> вместе с компаньонами <c>.vvd/.vtx/.phy/.ani</c>.</summary>
    Model = 3,

    /// <summary>Звук — <c>.wav/.mp3/.ogg</c> (в игре — <c>sound/…</c>).</summary>
    Sound = 4,

    /// <summary>Система частиц — <c>.pcf</c>.</summary>
    Particle = 5,

    /// <summary>Спрайт — <c>.spr</c> (и его <c>.vmt</c>).</summary>
    Sprite = 6,

    /// <summary>Шрифт — <c>.ttf/.otf</c>.</summary>
    Font = 7,

    /// <summary>Всё остальное, что встретилось в KeyValues.</summary>
    Other = 99,
}

/// <summary>Отображаемые имена и разбор расширений для <see cref="AssetType"/>.</summary>
public static class AssetTypeExtensions
{
    /// <summary>Человекочитаемое имя для интерфейса.</summary>
    public static string ToDisplayName(this AssetType type) => type switch
    {
        AssetType.Material => "Материал",
        AssetType.Texture => "Текстура",
        AssetType.Model => "Модель",
        AssetType.Sound => "Звук",
        AssetType.Particle => "Частицы",
        AssetType.Sprite => "Спрайт",
        AssetType.Font => "Шрифт",
        AssetType.Other => "Прочее",
        _ => "Неизвестно",
    };

    /// <summary>Короткий ярлык для колонки «Тип» (VMT, VTF, MDL…).</summary>
    public static string ToShortName(this AssetType type) => type switch
    {
        AssetType.Material => "VMT",
        AssetType.Texture => "VTF",
        AssetType.Model => "MDL",
        AssetType.Sound => "SND",
        AssetType.Particle => "PCF",
        AssetType.Sprite => "SPR",
        AssetType.Font => "TTF",
        AssetType.Other => "OTHER",
        _ => "?",
    };

    /// <summary>Стоит ли вообще пытаться упаковать ассеты этого типа.</summary>
    public static bool IsPackable(this AssetType type) => type is not (AssetType.Unknown or AssetType.Other);

    /// <summary>
    /// Определяет тип ассета по расширению файла. Расширение можно передавать как с точкой, так и без.
    /// </summary>
    public static AssetType FromExtension(string? extension) => extension?.TrimStart('.').ToLowerInvariant() switch
    {
        "vmt" => AssetType.Material,
        "vtf" => AssetType.Texture,
        "mdl" or "vvd" or "vtx" or "phy" or "ani" => AssetType.Model,
        "wav" or "mp3" or "ogg" => AssetType.Sound,
        "pcf" => AssetType.Particle,
        "spr" => AssetType.Sprite,
        "ttf" or "otf" => AssetType.Font,
        null or "" => AssetType.Unknown,
        _ => AssetType.Other,
    };
}
