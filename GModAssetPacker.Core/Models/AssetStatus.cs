namespace GModAssetPacker.Core.Models;

/// <summary>Жизненный цикл ассета: от «нашли ссылку в карте» до «записали в контейнер».</summary>
public enum AssetStatus
{
    /// <summary>Ссылка найдена, но файл ещё не искали.</summary>
    Pending = 0,

    /// <summary>Файл найден в содержимом игры или на диске — можно упаковывать.</summary>
    Resolved = 1,

    /// <summary>Файл не найден нигде: карта ссылается на отсутствующий ассет.</summary>
    Missing = 2,

    /// <summary>Стандартный контент игры (HL2 / CS:S / сам GMod) — исключён из упаковки.</summary>
    Stock = 3,

    /// <summary>Уже есть в целевом контейнере/папке аддона — повторно не пишем.</summary>
    AlreadyPacked = 4,

    /// <summary>Успешно записан в папку аддона или в LUMP_PAKFILE.</summary>
    Packed = 5,

    /// <summary>Пропущен намеренно (например, отключён фильтр по типу).</summary>
    Skipped = 6,

    /// <summary>Ошибка чтения или записи.</summary>
    Failed = 7,
}

/// <summary>Отображаемые имена и семантика состояний для интерфейса.</summary>
public static class AssetStatusExtensions
{
    /// <summary>Человекочитаемое имя состояния.</summary>
    public static string ToDisplayName(this AssetStatus status) => status switch
    {
        AssetStatus.Pending => "Ожидает",
        AssetStatus.Resolved => "Найден",
        AssetStatus.Missing => "Не найден",
        AssetStatus.Stock => "Стандартный",
        AssetStatus.AlreadyPacked => "Уже в сборке",
        AssetStatus.Packed => "Упакован",
        AssetStatus.Skipped => "Пропущен",
        AssetStatus.Failed => "Ошибка",
        _ => "—",
    };

    /// <summary>Требует ли состояние внимания пользователя.</summary>
    public static bool IsProblem(this AssetStatus status)
        => status is AssetStatus.Missing or AssetStatus.Failed;

    /// <summary>Считается ли ассет успешно обработанным.</summary>
    public static bool IsSuccess(this AssetStatus status)
        => status is AssetStatus.Resolved or AssetStatus.Packed or AssetStatus.AlreadyPacked;

    /// <summary>Состояние, при котором файл имеет смысл писать в контейнер.</summary>
    public static bool IsWritable(this AssetStatus status)
        => status is AssetStatus.Resolved;
}
