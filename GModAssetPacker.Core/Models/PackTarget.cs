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
        PackTarget.EmbeddedBsp => "Внутрь .bsp (нестабильно)",
        _ => "—",
    };

    /// <summary>Пояснение для пользователя.</summary>
    public static string ToDescription(this PackTarget target) => target switch
    {
        PackTarget.AddonFolder => "Разложить файлы в структуру папок аддона Garry's Mod",
        PackTarget.EmbeddedBsp => "Записать файлы в LUMP_PAKFILE карты (без сжатия, Store). "
                                  + "Режим отмечен как нестабильный: проверяйте результат в игре.",
        _ => string.Empty,
    };

    /// <summary>
    /// Режим помечен как нестабильный и требует подтверждения перед записью.
    /// </summary>
    /// <remarks>
    /// В режиме «внутрь .bsp» программа перезаписывает оглавление карты. Ошибка здесь
    /// стоит потерянной работы: движок отказывается загружать такую карту. Формат проверен
    /// на тестовых картах, но на всех вариантах BSP от разных компиляторов не гарантирован,
    /// поэтому перед записью спрашиваем подтверждение и пишем предупреждение в журнал.
    /// </remarks>
    public static bool IsExperimental(this PackTarget target) => target == PackTarget.EmbeddedBsp;

    /// <summary>Предупреждение, которое показывается при выборе режима.</summary>
    public const string ExperimentalWarning =
        "Режим в разработке. Программа перезаписывает оглавление карты: если что-то пойдёт не так, "
        + "движок откажется её загружать. Всегда сохраняйте исходный .bsp, результат пишется отдельным файлом.";
}