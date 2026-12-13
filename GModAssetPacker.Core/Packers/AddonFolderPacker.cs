using System.Text;
using System.Text.Json;

namespace GModAssetPacker.Core.Packers;

/// <summary>
/// Раскладывает ассеты в папку аддона Garry's Mod.
/// </summary>
/// <remarks>
/// Структура повторяет содержимое игры: <c>materials/…</c>, <c>models/…</c>, <c>sound/…</c>.
/// Рядом кладётся <c>addon.json</c> — без него Garry's Mod не покажет аддон в списке.
/// </remarks>
public sealed class AddonFolderPacker(bool overwriteExisting = false)
{
    private static readonly JsonSerializerOptions ManifestOptions = new() { WriteIndented = true };

    /// <summary>
    /// Записывает файлы в <paramref name="outputDirectory"/>.
    /// </summary>
    /// <param name="outputDirectory">Папка аддона (создаётся при необходимости).</param>
    /// <param name="sources">Ассеты для записи.</param>
    /// <param name="progress">Отчёты о ходе.</param>
    /// <param name="cancellationToken">Отмена.</param>
    public Task<PackResult> PackAsync(
        string outputDirectory,
        IReadOnlyList<PackSource> sources,
        IProgress<PackProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(sources);

        return WriteAsync(outputDirectory, sources, progress, cancellationToken);
    }

    private async Task<PackResult> WriteAsync(
        string outputDirectory,
        IReadOnlyList<PackSource> sources,
        IProgress<PackProgress>? progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(outputDirectory);

        var written = new List<string>();
        var warnings = new List<string>();
        var writtenCount = 0;
        var skippedCount = 0;
        var failedCount = 0;
        var bytes = 0L;
        var processed = 0;

        progress?.Report(new PackProgress("Подготовка папки", 0, sources.Count, outputDirectory));

        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            processed++;

            var asset = source.Asset;
            var destination = Path.Combine(outputDirectory, asset.LogicalPath.Replace('/', Path.DirectorySeparatorChar));
            progress?.Report(new PackProgress("Запись файлов", processed, sources.Count, asset.LogicalPath));

            try
            {
                var directory = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                if (File.Exists(destination) && !overwriteExisting)
                {
                    skippedCount++;
                    asset.Status = Models.AssetStatus.AlreadyPacked;
                    asset.Container = Path.GetFileName(outputDirectory);
                    continue;
                }

                await using var input = source.OpenRead();
                await using var output = new FileStream(
                    destination,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 64 * 1024,
                    useAsync: true);

                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);

                var size = output.Length;
                bytes += size;

                asset.Status = Models.AssetStatus.Packed;
                asset.Container = Path.GetFileName(outputDirectory);
                written.Add(asset.LogicalPath);
                writtenCount++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failedCount++;
                asset.Status = Models.AssetStatus.Failed;
                asset.ErrorMessage = ex.Message;
                warnings.Add($"{asset.LogicalPath}: {ex.Message}");
            }
        }

        await WriteManifestAsync(outputDirectory, cancellationToken).ConfigureAwait(false);

        progress?.Report(new PackProgress("Готово", sources.Count, sources.Count, outputDirectory));

        return new PackResult
        {
            OutputPath = outputDirectory,
            WrittenCount = writtenCount,
            SkippedCount = skippedCount,
            FailedCount = failedCount,
            BytesWritten = bytes,
            WrittenFiles = written,
            Warnings = warnings,
        };
    }

    /// <summary>Пишет <c>addon.json</c> — манифест аддона Garry's Mod.</summary>
    private static async Task WriteManifestAsync(string outputDirectory, CancellationToken cancellationToken)
    {
        var manifestPath = Path.Combine(outputDirectory, "addon.json");

        var manifest = new
        {
            title = Path.GetFileName(outputDirectory.TrimEnd(Path.DirectorySeparatorChar)),
            type = "map",
            tags = Array.Empty<string>(),
            ignore = new[] { "*.psd", "*.vcproj", "*.svn*", "*.git*", "*.md", "*.zip" },
        };

        var json = JsonSerializer.Serialize(manifest, ManifestOptions);

        await File.WriteAllTextAsync(
            manifestPath,
            json + Environment.NewLine,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            cancellationToken).ConfigureAwait(false);
    }
}