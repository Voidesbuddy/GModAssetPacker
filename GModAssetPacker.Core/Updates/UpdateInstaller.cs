using System.IO.Compression;
using System.Text;

namespace GModAssetPacker.Core.Updates;

/// <summary>Параметры скрипта, который заменит работающий <c>.exe</c> после закрытия программы.</summary>
/// <param name="TargetExecutable">Файл, который нужно заменить.</param>
/// <param name="SourceExecutable">Новая версия этого файла.</param>
/// <param name="ProcessId">Процесс, завершения которого нужно дождаться.</param>
/// <param name="RestartApplication">Запускать ли программу заново после замены.</param>
/// <param name="FallbackDirectory">Что открыть, если замена не удалась (например, нет прав на запись).</param>
public sealed record UpdaterScript(
    string TargetExecutable,
    string SourceExecutable,
    int ProcessId,
    bool RestartApplication = true,
    string? FallbackDirectory = null);

/// <summary>
/// Скачивает и подготавливает обновление.
/// </summary>
/// <remarks>
/// <para>
/// Запущенный <c>.exe</c> нельзя перезаписать на месте — Windows держит файл открытым. Поэтому
/// программа скачивает архив, распаковывает его рядом и передаёт эстафету маленькому скрипту
/// PowerShell: тот ждёт завершения процесса, копирует новый файл поверх старого и запускает его.
/// </para>
/// <para>
/// Скрипт пишется в кодировке UTF-8 с BOM: иначе PowerShell 5.1 прочитал бы русские буквы в путях
/// как ANSI и не нашёл файлы.
/// </para>
/// </remarks>
public sealed class UpdateInstaller : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private bool _disposed;

    /// <summary>Создаёт установщик.</summary>
    /// <param name="handler">Подмена транспорта — нужна для проверок без сети.</param>
    public UpdateInstaller(HttpMessageHandler? handler = null)
    {
        _ownsHttpClient = handler is null;
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromMinutes(10);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("GModAssetPacker");
    }

    /// <summary>Куда складывать обновление: папка «Загрузки», а если её нет — временная.</summary>
    public static string DefaultDownloadDirectory
    {
        get
        {
            var downloads = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads");

            return Directory.Exists(downloads) ? downloads : Path.GetTempPath();
        }
    }

    /// <summary>Скачивает архив обновления и возвращает путь к нему.</summary>
    /// <param name="release">Релиз с приложенным архивом.</param>
    /// <param name="destinationDirectory">Куда сохранить архив.</param>
    /// <param name="progress">Прогресс 0..1, если сервер отдал размер.</param>
    /// <param name="cancellationToken">Отмена.</param>
    public async Task<string> DownloadAsync(
        UpdateRelease release,
        string destinationDirectory,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);

        if (!release.CanDownload)
        {
            throw new InvalidOperationException($"У релиза {release.TagName} нет приложенного архива.");
        }

        Directory.CreateDirectory(destinationDirectory);

        var fileName = string.IsNullOrWhiteSpace(release.AssetName)
            ? $"GModAssetPacker-{release.Version}-win-x64.zip"
            : Path.GetFileName(release.AssetName);

        var path = Path.Combine(destinationDirectory, fileName);

        using var response = await _http
            .GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? release.AssetSize;

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);

        var buffer = new byte[1 << 16];
        long copied = 0;

        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            copied += read;

            if (total > 0)
            {
                progress?.Report(Math.Min(1.0, copied / (double)total));
            }
        }

        progress?.Report(1.0);
        return path;
    }

    /// <summary>Распаковывает архив и возвращает путь к исполняемому файлу внутри него.</summary>
    public static string Extract(string archivePath, string destinationDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        Directory.CreateDirectory(destinationDirectory);
        ZipFile.ExtractToDirectory(archivePath, destinationDirectory, overwriteFiles: true);

        return Directory
            .EnumerateFiles(destinationDirectory, "*.exe", SearchOption.AllDirectories)
            .FirstOrDefault()
            ?? throw new InvalidDataException($"В архиве «{Path.GetFileName(archivePath)}» нет исполняемого файла.");
    }

    /// <summary>Собирает текст скрипта замены. Вынесено отдельно, чтобы можно было проверить содержимое.</summary>
    /// <remarks>
    /// Литерал с двумя <c>$</c>: в теле скрипта много фигурных скобок PowerShell, а в таком литерале
    /// они остаются обычными символами, и подстановка идёт только через двойные <c>{{ }}</c>.
    /// </remarks>
    public static string BuildScript(UpdaterScript options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var restart = options.RestartApplication
            ? $"Start-Process -FilePath {Quote(options.TargetExecutable)}"
            : "# перезапуск отключён";

        var fallback = string.IsNullOrWhiteSpace(options.FallbackDirectory)
            ? "# запасной вариант не задан"
            : $"Start-Process -FilePath {Quote(options.FallbackDirectory)}";

        return $$"""
            # Обновление GMod Asset Packer: ждём закрытия программы и подменяем файл.
            $ErrorActionPreference = 'SilentlyContinue'
            $target = {{Quote(options.TargetExecutable)}}
            $source = {{Quote(options.SourceExecutable)}}
            $targetPid = {{options.ProcessId}}

            for ($i = 0; $i -lt 240; $i++) {
                if (-not (Get-Process -Id $targetPid -ErrorAction SilentlyContinue)) { break }
                Start-Sleep -Milliseconds 500
            }

            Copy-Item -LiteralPath $source -Destination $target -Force

            if (Test-Path -LiteralPath $target) {
                {{restart}}
            } else {
                {{fallback}}
            }

            Remove-Item -LiteralPath $PSCommandPath -Force
            """;
    }

    /// <summary>Записывает скрипт в файл и возвращает путь к нему.</summary>
    public static string WriteScript(UpdaterScript options, string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        Directory.CreateDirectory(directory);

        var path = Path.Combine(directory, $"gmodap-update-{Guid.NewGuid():N}.ps1");

        // UTF-8 с BOM: PowerShell 5.1 иначе прочитает файл как ANSI и сломает не-ASCII пути.
        File.WriteAllText(path, BuildScript(options), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        return path;
    }

    /// <summary>Запускает скрипт замены в отдельном процессе, скрыто.</summary>
    public static void Run(string scriptPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptPath);

        var startInfo = new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
        };

        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);

        System.Diagnostics.Process.Start(startInfo);
    }

    /// <summary>Экранирует путь для одинарных кавычек PowerShell.</summary>
    private static string Quote(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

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