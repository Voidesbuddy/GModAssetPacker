namespace GModAssetPacker.UI.ViewModels;

/// <summary>Вид всплывающего уведомления внизу окна — задаёт его цвет.</summary>
public enum NoticeKind
{
    /// <summary>Нейтральное сообщение.</summary>
    Info = 0,

    /// <summary>Всё в порядке: обновлений нет, операция завершена.</summary>
    Success = 1,

    /// <summary>Есть обновление или что-то требует внимания.</summary>
    Warning = 2,

    /// <summary>Ошибка.</summary>
    Error = 3,
}
