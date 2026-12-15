namespace GModAssetPacker.UI.Services;

/// <summary>
/// Обёртка над системными диалогами и проводником.
/// </summary>
/// <remarks>
/// ViewModel не должна знать про <c>Microsoft.Win32</c> и <c>Process.Start</c>: иначе её нельзя
/// протестировать и она перестаёт быть Blend-friendly. Все взаимодействия с оболочкой идут через этот интерфейс.
/// </remarks>
public interface IFileDialogService
{
    /// <summary>Диалог выбора одного файла. Возвращает <see langword="null"/>, если пользователь отменил выбор.</summary>
    /// <param name="title">Заголовок диалога.</param>
    /// <param name="filter">Фильтр в формате Win32, например <c>Карты (*.vmf)|*.vmf</c>.</param>
    /// <param name="initialPath">Путь к папке или файлу, с которого открыть диалог.</param>
    string? PickFile(string title, string filter, string? initialPath = null);

    /// <summary>Показывает диалог выбора папки. Возвращает <see langword="null"/>, если пользователь отменил выбор.</summary>
    string? PickFolder(string title, string? initialDirectory = null);

    /// <summary>Открывает проводник с выделением указанного файла или папки.</summary>
    void RevealInExplorer(string path);

    /// <summary>Открывает ссылку в браузере по умолчанию.</summary>
    void OpenUrl(string url);

    /// <summary>Спрашивает подтверждение. Возвращает <see langword="true"/>, если пользователь согласился.</summary>
    /// <param name="title">Заголовок окна.</param>
    /// <param name="message">Что именно подтверждается.</param>
    bool Confirm(string title, string message);
}
