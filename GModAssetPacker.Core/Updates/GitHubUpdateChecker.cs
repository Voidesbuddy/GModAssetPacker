using System.Net;
using System.Text.Json;

namespace GModAssetPacker.Core.Updates;

/// <summary>
/// Проверяет обновления по последнему релизу на GitHub.
/// </summary>
/// <remarks>
/// <para>
/// Используется публичный API <c>/releases/latest</c>: он возвращает только опубликованные релизы
/// и не требует авторизации. Для анонимных запросов GitHub даёт 60 обращений в час на IP — для
/// проверки при запуске этого с запасом достаточно.
/// </para>
/// <para>
/// Метод <see cref="CheckAsync"/> намеренно не бросает исключений: отсутствие сети или недоступность
/// GitHub — это штатная ситуация, о которой приложение сообщает уведомлением, а не падением.
/// </para>
/// </remarks>
public sealed class GitHubUpdateChecker : IUpdateChecker, IDisposable
{
    /// <summary>Репозиторий проекта по умолчанию.</summary>
    public const string DefaultRepository = "Voidesbuddy/GModAssetPacker";

    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly string _repository;
    private bool _disposed;

    /// <summary>Создаёт проверяльщик.</summary>
    /// <param name="currentVersion">Версия запущенной программы.</param>
    /// <param name="repository">Репозиторий в виде <c>владелец/имя</c>.</param>
    /// <param name="handler">Подмена транспорта — нужна для проверок без сети.</param>
    public GitHubUpdateChecker(
        Version currentVersion,
        string repository = DefaultRepository,
        HttpMessageHandler? handler = null)
    {
        CurrentVersion = ReleaseVersion.Normalize(currentVersion ?? throw new ArgumentNullException(nameof(currentVersion)));
        _repository = string.IsNullOrWhiteSpace(repository) ? DefaultRepository : repository;
        _ownsHttpClient = handler is null;

        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromSeconds(15);

        // GitHub требует User-Agent и без него отвечает 403.
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("GModAssetPacker");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    /// <inheritdoc />
    public Version CurrentVersion { get; }

    /// <inheritdoc />
    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _http
                .GetAsync($"https://api.github.com/repos/{_repository}/releases/latest", cancellationToken)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return UpdateCheckResult.UpToDate(CurrentVersion, "Опубликованных релизов пока нет.");
            }

            if (response.StatusCode is HttpStatusCode.Forbidden or (HttpStatusCode)429)
            {
                return UpdateCheckResult.Failed(CurrentVersion, "GitHub ограничил частоту запросов, попробуйте позже.");
            }

            if (!response.IsSuccessStatusCode)
            {
                return UpdateCheckResult.Failed(CurrentVersion, $"GitHub ответил кодом {(int)response.StatusCode}.");
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var release = ParseRelease(json);

            if (release is null)
            {
                return UpdateCheckResult.Failed(CurrentVersion, "Не удалось разобрать ответ GitHub.");
            }

            return release.Version > CurrentVersion
                ? UpdateCheckResult.UpdateAvailable(release, CurrentVersion)
                : UpdateCheckResult.UpToDate(CurrentVersion, $"Установлена последняя версия — {CurrentVersion.ToString(3)}.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return UpdateCheckResult.Failed(CurrentVersion, $"Не удалось проверить обновления: {ex.Message}");
        }
    }

    /// <summary>Разбирает ответ GitHub. <see langword="null"/> — если тег или версия не читаются.</summary>
    public static UpdateRelease? ParseRelease(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var tag = GetString(root, "tag_name");
        if (!ReleaseVersion.TryParse(tag, out var version))
        {
            return null;
        }

        var name = GetString(root, "name") ?? tag ?? version.ToString();
        var notes = GetString(root, "body");
        var releaseUrl = GetString(root, "html_url") ?? string.Empty;
        var publishedAt = DateTimeOffset.TryParse(GetString(root, "published_at"), out var parsed) ? parsed : (DateTimeOffset?)null;

        var (downloadUrl, assetName, assetSize) = PickAsset(root);

        return new UpdateRelease(version, tag ?? version.ToString(), name, notes, releaseUrl, downloadUrl, assetName, assetSize, publishedAt);
    }

    /// <summary>Выбирает из релиза архив с программой: <c>*win-x64.zip</c>, иначе просто первый zip.</summary>
    private static (string? Url, string? Name, long Size) PickAsset(JsonElement root)
    {
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return (null, null, 0);
        }

        string? fallbackUrl = null;
        string? fallbackName = null;
        long fallbackSize = 0;

        foreach (var asset in assets.EnumerateArray())
        {
            var name = GetString(asset, "name");
            var url = GetString(asset, "browser_download_url");

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)
                || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var size = asset.TryGetProperty("size", out var sizeElement) && sizeElement.TryGetInt64(out var parsedSize)
                ? parsedSize
                : 0;

            if (name.Contains("win-x64", StringComparison.OrdinalIgnoreCase))
            {
                return (url, name, size);
            }

            fallbackUrl ??= url;
            fallbackName ??= name;
            fallbackSize = fallbackSize == 0 ? size : fallbackSize;
        }

        return (fallbackUrl, fallbackName, fallbackSize);
    }

    private static string? GetString(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }
}