using System.Buffers.Binary;
using System.IO.Compression;
using GModAssetPacker.Core.Models;
using GModAssetPacker.Core.Scanners.Bsp;

namespace GModAssetPacker.Core.Packers;

/// <summary>
/// Встраивает ассеты в карту — в ZIP-архив внутри <c>LUMP_PAKFILE</c>.
/// </summary>
/// <remarks>
/// <para>
/// Ключевое ограничение движка: Source читает пакфайл внутри <c>.bsp</c> только без сжатия,
/// поэтому каждая запись добавляется с <see cref="CompressionLevel.NoCompression"/>. Сжатый архив
/// игра просто проигнорирует, и материалы останутся «шахматкой».
/// </para>
/// <para>
/// Запись идёт в новый файл: старый участок пакфайла вырезается, остальные lump'ы сдвигаются,
/// их смещения в оглавлении пересчитываются, а новый архив дописывается в конец карты.
/// Так файл не растёт от каждой перепаковки мусором.
/// </para>
/// </remarks>
public static class BspPakPacker
{
    private const int MagicValue = 0x50534256; // "VBSP"
    private const int LumpCount = 64;
    private const int LumpEntrySize = 16;
    private const int HeaderSize = 8 + (LumpCount * LumpEntrySize);

    /// <summary>
    /// Номер lump'а с архивом. Берётся из перечисления, а не пишется числом:
    /// ошибка здесь означает запись архива в чужой участок карты.
    /// </summary>
    private const int PakFileLumpIndex = (int)BspLumpType.PakFile;

    /// <summary>Сигнатура ZIP-архива.</summary>
    private static readonly byte[] ZipSignature = [(byte)'P', (byte)'K', 0x03, 0x04];

    /// <summary>
    /// Собирает новую карту с упакованными внутрь ассетами.
    /// </summary>
    /// <param name="sourceBspPath">Исходная карта.</param>
    /// <param name="outputBspPath">Куда записать результат (может совпадать с исходной).</param>
    /// <param name="sources">Ассеты для встраивания.</param>
    /// <param name="progress">Отчёты о ходе.</param>
    /// <param name="cancellationToken">Отмена.</param>
    public static async Task<PackResult> PackAsync(
        string sourceBspPath,
        string outputBspPath,
        IReadOnlyList<PackSource> sources,
        IProgress<PackProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceBspPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputBspPath);
        ArgumentNullException.ThrowIfNull(sources);

        return await Task.Run(
            () => PackCore(sourceBspPath, outputBspPath, sources, progress, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    private static PackResult PackCore(
        string sourceBspPath,
        string outputBspPath,
        IReadOnlyList<PackSource> sources,
        IProgress<PackProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(sourceBspPath))
        {
            throw new FileNotFoundException("Скомпилированная карта не найдена.", sourceBspPath);
        }

        var warnings = new List<string>();
        var written = new List<string>();
        var writtenCount = 0;
        var skippedCount = 0;
        var failedCount = 0;
        var bytes = 0L;

        var outputDirectory = Path.GetDirectoryName(Path.GetFullPath(outputBspPath));
        if (!string.IsNullOrEmpty(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        var tempZipPath = Path.Combine(
            string.IsNullOrEmpty(outputDirectory) ? "." : outputDirectory,
            $"gmodap-{Guid.NewGuid():N}.tmp");

        try
        {
            progress?.Report(new PackProgress("Сборка архива", 0, sources.Count, null));

            using (var source = new FileStream(sourceBspPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var (offsets, lengths) = ReadLumpTable(source);
                var (oldPakOffset, oldPakLength) = (offsets[PakFileLumpIndex], lengths[PakFileLumpIndex]);

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                BuildArchive(
                    source,
                    oldPakOffset,
                    oldPakLength,
                    sources,
                    tempZipPath,
                    seen,
                    ref writtenCount,
                    ref skippedCount,
                    ref failedCount,
                    ref bytes,
                    written,
                    warnings,
                    progress,
                    cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new PackProgress("Запись карты", 0, 0, Path.GetFileName(outputBspPath)));

                WritePackedBsp(
                    source,
                    offsets,
                    lengths,
                    oldPakOffset,
                    oldPakLength,
                    tempZipPath,
                    outputBspPath,
                    cancellationToken);
            }

            progress?.Report(new PackProgress("Готово", sources.Count, sources.Count, Path.GetFileName(outputBspPath)));

            return new PackResult
            {
                OutputPath = outputBspPath,
                WrittenCount = writtenCount,
                SkippedCount = skippedCount,
                FailedCount = failedCount,
                BytesWritten = bytes,
                WrittenFiles = written,
                Warnings = warnings,
            };
        }
        finally
        {
            TryDelete(tempZipPath);
        }
    }

    /// <summary>Собирает новый ZIP: сначала то, что уже было в карте, затем новые файлы — всё без сжатия.</summary>
    private static void BuildArchive(
        FileStream source,
        int oldPakOffset,
        int oldPakLength,
        IReadOnlyList<PackSource> sources,
        string tempZipPath,
        HashSet<string> seen,
        ref int writtenCount,
        ref int skippedCount,
        ref int failedCount,
        ref long bytes,
        List<string> written,
        List<string> warnings,
        IProgress<PackProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var archiveStream = new FileStream(tempZipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 64 * 1024);
        using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create, leaveOpen: true);

        // 1. Переносим то, что уже было упаковано внутрь карты. Записи читаются и пишутся заново
        //    без сжатия — заодно чинится чужой сжатый пакфайл, если он был.
        if (oldPakLength > 0)
        {
            try
            {
                using var existingStream = new SubStream(source, oldPakOffset, oldPakLength);
                using var existing = new ZipArchive(existingStream, ZipArchiveMode.Read);

                foreach (var entry in existing.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (string.IsNullOrEmpty(entry.FullName) || entry.FullName.EndsWith('/'))
                    {
                        continue;
                    }

                    var name = entry.FullName.Replace('\\', '/').ToLowerInvariant();
                    if (!seen.Add(name))
                    {
                        continue;
                    }

                    var target = archive.CreateEntry(name, CompressionLevel.NoCompression);
                    using var targetStream = target.Open();
                    using var entryStream = entry.Open();
                    entryStream.CopyTo(targetStream);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                warnings.Add($"Старый LUMP_PAKFILE не прочитан ({ex.GetType().Name}); он будет заменён целиком.");
            }
        }

        // 2. Добавляем новые файлы.
        var processed = 0;
        foreach (var item in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            processed++;

            var asset = item.Asset;
            progress?.Report(new PackProgress("Упаковка файлов", processed, sources.Count, asset.LogicalPath));

            var name = asset.LogicalPath.Replace('\\', '/').ToLowerInvariant();

            if (!seen.Add(name))
            {
                // Файл уже внутри карты — второй раз не пишем.
                skippedCount++;
                asset.Status = AssetStatus.AlreadyPacked;
                continue;
            }

            try
            {
                var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);

                long copied;
                using (var target = entry.Open())
                using (var input = item.OpenRead())
                {
                    // Длину считаем сами: у записи, открытой на запись, ZipArchive не отдаёт размеры.
                    copied = CopyCounting(input, target);
                }

                bytes += copied;
                asset.Status = AssetStatus.Packed;
                written.Add(name);
                writtenCount++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                failedCount++;
                asset.Status = AssetStatus.Failed;
                asset.ErrorMessage = ex.Message;
                warnings.Add($"{name}: {ex.Message}");
            }
        }

        archiveStream.Flush();
    }

    /// <summary>Пишет новую карту: вырезает старый пакфайл, пересчитывает смещения и дописывает архив.</summary>
    private static void WritePackedBsp(
        FileStream source,
        int[] offsets,
        int[] lengths,
        int oldPakOffset,
        int oldPakLength,
        string zipPath,
        string outputBspPath,
        CancellationToken cancellationToken)
    {
        var sourceLength = (int)source.Length;
        var newPakOffset = sourceLength - oldPakLength;
        var zipLength = (int)new FileInfo(zipPath).Length;

        // Заголовок готовим в памяти: смещения lump'ов после вырезанного участка уменьшаются.
        var header = new byte[HeaderSize];
        source.Position = 0;
        source.ReadExactly(header);

        for (var i = 0; i < LumpCount; i++)
        {
            var entryOffset = 8 + (i * LumpEntrySize);

            if (i == PakFileLumpIndex)
            {
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(entryOffset), newPakOffset);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(entryOffset + 4), zipLength);
                continue;
            }

            if (oldPakLength > 0 && offsets[i] >= oldPakOffset + oldPakLength)
            {
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(entryOffset), offsets[i] - oldPakLength);
            }
        }

        var destinationPath = Path.GetFullPath(outputBspPath);
        var sourcePath = Path.GetFullPath(source.Name);
        var overwriteSource = string.Equals(destinationPath, sourcePath, StringComparison.OrdinalIgnoreCase);

        // Если результат совпадает с исходником, пишем рядом и подменяем в конце.
        var targetPath = overwriteSource ? destinationPath + ".packing" : destinationPath;

        try
        {
            using (var output = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                output.Write(header);

                // Всё, что было в файле до старого пакфайла, и всё, что после него.
                // Если пакфайла не было, копируем файл целиком после заголовка.
                if (oldPakLength > 0)
                {
                    CopyRange(source, output, HeaderSize, oldPakOffset, cancellationToken);
                    CopyRange(source, output, oldPakOffset + oldPakLength, sourceLength, cancellationToken);
                }
                else
                {
                    CopyRange(source, output, HeaderSize, sourceLength, cancellationToken);
                }

                // Новый архив — в конец.
                using var zip = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
                zip.CopyTo(output);
            }

            if (overwriteSource)
            {
                File.Move(targetPath, destinationPath, overwrite: true);
            }
        }
        finally
        {
            if (overwriteSource && File.Exists(targetPath))
            {
                TryDelete(targetPath);
            }
        }
    }

    /// <summary>Копирует поток и возвращает число скопированных байт.</summary>
    private static long CopyCounting(Stream from, Stream to)
    {
        var buffer = new byte[80 * 1024];
        long total = 0;

        while (true)
        {
            var read = from.Read(buffer, 0, buffer.Length);
            if (read == 0)
            {
                return total;
            }

            to.Write(buffer, 0, read);
            total += read;
        }
    }

    private static void CopyRange(FileStream source, FileStream output, int from, int to, CancellationToken cancellationToken)
    {
        if (to <= from)
        {
            return;
        }

        source.Position = from;
        var remaining = to - from;
        var buffer = new byte[Math.Min(1 << 20, remaining)];

        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var read = source.Read(buffer, 0, Math.Min(buffer.Length, remaining));
            if (read == 0)
            {
                break;
            }

            output.Write(buffer, 0, read);
            remaining -= read;
        }
    }

    /// <summary>Читает заголовок и таблицу lump'ов, попутно проверяя сигнатуру.</summary>
    private static (int[] Offsets, int[] Lengths) ReadLumpTable(FileStream source)
    {
        if (source.Length < HeaderSize)
        {
            throw new InvalidDataException("Файл слишком мал для BSP.");
        }

        Span<byte> header = stackalloc byte[HeaderSize];
        source.Position = 0;
        source.ReadExactly(header);

        if (BinaryPrimitives.ReadInt32LittleEndian(header) != MagicValue)
        {
            throw new InvalidDataException($"«{Path.GetFileName(source.Name)}» не является BSP (нет сигнатуры VBSP).");
        }

        var offsets = new int[LumpCount];
        var lengths = new int[LumpCount];

        for (var i = 0; i < LumpCount; i++)
        {
            var entryOffset = 8 + (i * LumpEntrySize);
            offsets[i] = BinaryPrimitives.ReadInt32LittleEndian(header[entryOffset..]);
            lengths[i] = BinaryPrimitives.ReadInt32LittleEndian(header[(entryOffset + 4)..]);
        }

        return (offsets, lengths);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Временный файл останется — не повод падать.
        }
    }
}