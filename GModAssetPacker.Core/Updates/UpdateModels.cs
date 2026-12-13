namespace GModAssetPacker.Core.Updates;

/// <summary>Чем закончилась проверка обновлений.</summary>
public enum UpdateCheckStatus
{
    /// <summary>Доступна версия новее установленной.</summary>
    UpdateAvailable = 0,

    /// <summary>Установлена последняя версия.</summary>
    UpToDate = 1,

    /// <summary>Проверить не удалось: нет сети, GitHub недоступен, ответ не разобран.</summary>
    Failed = 2,
}

/// <summary>Найденный релиз на GitHub.</summary>
/// <param name="Version">Версия из тега, уже разобранная для сравнения.</param>
/// <param name="TagName">Тег как он есть на GitHub (<c>v0.2.0</c>).</param>
/// <param name="Name">Название релиза.</param>
/// <param name="Notes">Описание изменений (markdown).</param>
/// <param name="ReleaseUrl">Страница релиза.</param>
/// <param name="DownloadUrl">Прямая ссылка на архив с программой (если он приложен).</param>
/// <param name="AssetName">Имя файла архива.</param>
/// <param name="AssetSize">Размер архива в байтах.</param>
/// <param name="PublishedAt">Когда релиз опубликован.</param>
public sealed record UpdateRelease(
    Version Version,
    string TagName,
    string Name,
    string? Notes,
    string ReleaseUrl,
    string? DownloadUrl,
    string? AssetName,
    long AssetSize,
    DateTimeOffset? PublishedAt)
{
    /// <summary>Версия для показа человеку: три компонента, без служебного четвёртого.</summary>
    public string VersionText => Version.ToString(3);

    /// <summary>Есть ли приложенный архив — без него обновиться автоматически нельзя.</summary>
    public bool CanDownload => !string.IsNullOrWhiteSpace(DownloadUrl);

    /// <summary>Человекочитаемый размер архива.</summary>
    public string SizeText => AssetSize <= 0 ? "—" : FormatSize(AssetSize);

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} Б",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} КБ",
        _ => $"{bytes / (1024.0 * 1024):0.##} МБ",
    };
}

/// <summary>Итог проверки: статус, найденный релиз и готовое сообщение для интерфейса.</summary>
/// <param name="Status">Что получилось.</param>
/// <param name="Release">Найденный релиз (если он новее установленного).</param>
/// <param name="CurrentVersion">Версия установленной программы.</param>
/// <param name="Message">Текст для уведомления.</param>
public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    UpdateRelease? Release,
    Version CurrentVersion,
    string Message)
{
    /// <summary>Доступно обновление.</summary>
    public bool HasUpdate => Status == UpdateCheckStatus.UpdateAvailable;

    /// <summary>Проверка прошла успешно (неважно, есть обновление или нет).</summary>
    public bool IsSuccess => Status != UpdateCheckStatus.Failed;

    /// <summary>Создаёт результат «доступно обновление».</summary>
    public static UpdateCheckResult UpdateAvailable(UpdateRelease release, Version current)
        => new(
            UpdateCheckStatus.UpdateAvailable,
            release,
            current,
            $"Доступна версия {release.VersionText}, у вас {current.ToString(3)}.");

    /// <summary>Создаёт результат «обновлений нет».</summary>
    public static UpdateCheckResult UpToDate(Version current, string? message = null)
        => new(
            UpdateCheckStatus.UpToDate,
            null,
            current,
            message ?? $"Установлена последняя версия — {current.ToString(3)}.");

    /// <summary>Создаёт результат «проверить не удалось».</summary>
    public static UpdateCheckResult Failed(Version current, string message)
        => new(UpdateCheckStatus.Failed, null, current, message);
}

/// <summary>Проверка обновлений.</summary>
public interface IUpdateChecker
{
    /// <summary>Версия установленной программы.</summary>
    Version CurrentVersion { get; }

    /// <summary>Спрашивает GitHub о последнем релизе. Исключений не бросает: ошибки приходят статусом <see cref="UpdateCheckStatus.Failed"/>.</summary>
    Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default);
}

/// <summary>Разбор версий из тегов GitHub.</summary>
public static class ReleaseVersion
{
    /// <summary>
    /// Дополняет версию до четырёх компонентов.
    /// </summary>
    /// <remarks>
    /// <see cref="Version"/> считает отсутствующий компонент равным −1, поэтому <c>0.2.0.0</c>
    /// оказалось бы «новее» <c>0.2.0</c> — и программа предлагала бы обновиться до самой себя.
    /// Версия сборки всегда четырёхкомпонентная, поэтому сравнивать нужно тоже четырёхкомпонентные.
    /// </remarks>
    public static Version Normalize(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);

        return new Version(
            version.Major,
            version.Minor,
            Math.Max(version.Build, 0),
            Math.Max(version.Revision, 0));
    }

    /// <summary>
    /// Понимает теги вида <c>v0.2.0</c>, <c>0.2</c>, <c>v1.0.0-beta.1</c>.
    /// Возвращает <see langword="false"/>, если версию выделить не удалось.
    /// </summary>
    public static bool TryParse(string? tag, out Version version)
    {
        version = new Version(0, 0, 0, 0);

        if (string.IsNullOrWhiteSpace(tag))
        {
            return false;
        }

        var text = tag.Trim().TrimStart('v', 'V');

        // Отбрасываем предрелизные хвосты: 1.0.0-beta.1 → 1.0.0
        var cut = text.IndexOfAny(['-', '+', ' ']);
        if (cut > 0)
        {
            text = text[..cut];
        }

        if (!Version.TryParse(text, out var parsed))
        {
            return false;
        }

        version = Normalize(parsed);
        return true;
    }
}