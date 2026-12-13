namespace GModAssetPacker.Core.Models;

/// <summary>Куда приложение складывает найденные кастомные ассеты.</summary>
public enum PackTarget
{
    /// <summary>Отдельная папка аддона: <c>&lt;output&gt;/materials/…</c>, <c>&lt;output&gt;/models/…</c>.</summary>
    AddonFolder = 0,

    /// <summary>Внутрь самой карты — ZIP-архив без сжатия в <c>LUMP_PAKFILE</c>.</summary>
    EmbeddedBsp = 1,
}

/// <summary>Отображаемые имена и пояснения для режимов упаковки.</summary>
public static class PackTargetExtensions
{
    /// <summary>Короткое имя режима.</summary>
    public static string ToDisplayName(this PackTarget target) => target switch
    {
        PackTarget.AddonFolder => "Аддон (папка)",
        PackTarget.EmbeddedBsp => "Внутрь .bsp",
        _ => "—",
    };

    /// <summary>Пояснение для пользователя.</summary>
    public static string ToDescription(this PackTarget target) => target switch
    {
        PackTarget.AddonFolder => "Разложить файлы в структуру папок аддона Garry's Mod",
        PackTarget.EmbeddedBsp => "Записать файлы в LUMP_PAKFILE карты (без сжатия, Store)",
        _ => string.Empty,
    };
}
