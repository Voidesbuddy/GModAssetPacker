using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using GModAssetPacker.Core.Models;
using GModAssetPacker.Core.Scanners.Bsp;
using ValveKeyValue;

namespace GModAssetPacker.Core.Scanners;

/// <summary>
/// Разбирает скомпилированную карту (<c>.bsp</c>) и собирает ссылки на ассеты.
/// </summary>
/// <remarks>
/// Источники ссылок в BSP:
/// <list type="number">
///   <item>lump ENTITIES — модели, звуки, частицы, спрайты, небо (та же логика, что для VMF);</item>
///   <item>lump TEXDATA — имена материалов всех граней брашей, включая дисплейсменты;</item>
///   <item>lump OVERLAYS — материалы декалей-оверлеев, их в TEXDATA нет;</item>
///   <item>lump PAKFILE — то, что уже упаковано внутрь карты.</item>
/// </list>
/// </remarks>
public sealed partial class BspScanner(AssetOrigin origin = AssetOrigin.Bsp) : IAssetScanner
{
    /// <summary>Ожидаемый размер записи <c>texdata_t</c> и смещение индекса имени в ней.</summary>
    private const int TexDataStride = 32;
    private const int TexDataNameIndexOffset = 12;

    /// <inheritdoc />
    public string Name => "BSP";

    /// <inheritdoc />
    public bool CanScan(string filePath)
        => Path.GetExtension(filePath).Equals(".bsp", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public async Task<AssetScanResult> ScanAsync(
        string filePath,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("Скомпилированная карта не найдена.", filePath);
        }

        var fileName = Path.GetFileName(filePath);
        progress?.Report(new ScanProgress("Чтение .bsp", 0, 0, fileName));

        // Всё чтение BSP — синхронные seek-based операции, поэтому уводим на пул потоков целиком.
        return await Task.Run(
            () => ScanCore(filePath, fileName, progress, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    private AssetScanResult ScanCore(
        string filePath,
        string fileName,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var bsp = BspFile.Open(filePath);

        var warnings = new List<string>();
        var references = new List<AssetReference>();

        if (bsp.Version is < 19 or > 22)
        {
            warnings.Add($"{fileName}: неожиданная версия BSP {bsp.Version} — разбор может быть неполным.");
        }

        // 1. Сущности.
        progress?.Report(new ScanProgress("Разбор сущностей", 0, 0, fileName));
        var entityLump = bsp.ReadLump(BspLumpType.Entities);
        var walker = new KeyValuesAssetWalker(origin, progress, cancellationToken);

        if (entityLump.Length == 0)
        {
            warnings.Add($"{fileName}: нет lump ENTITIES.");
        }
        else
        {
            var entityText = Encoding.UTF8.GetString(entityLump).TrimEnd('\0');
            var document = ParseEntityLump(entityText, warnings, fileName);

            if (document is not null)
            {
                walker.Run(document);
            }
        }

        walker.EnsureWorldPresent(fileName);
        references.AddRange(walker.References);
        warnings.AddRange(walker.Warnings.Where(w => !warnings.Contains(w)));

        // 2. Материалы граней брашей.
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new ScanProgress("Разбор материалов", 0, 0, fileName));

        var faceMaterials = ReadTexDataMaterials(bsp, warnings, fileName);
        foreach (var material in faceMaterials)
        {
            var reference = AssetReference.Create(material, AssetType.Material, origin, "bsp:texdata");
            if (reference is not null)
            {
                references.Add(reference.Value);
            }
        }

        // 3. Оверлеи: их материалы не попадают в TEXDATA.
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var material in ReadOverlayMaterials(bsp))
        {
            var reference = AssetReference.Create(material, AssetType.Material, origin, "bsp:overlay");
            if (reference is not null)
            {
                references.Add(reference.Value);
            }
        }

        // 4. Что уже встроено в карту.
        var embedded = ReadPakFileEntries(bsp, warnings, fileName);

        progress?.Report(new ScanProgress("Готово", 1, 1, fileName));

        return new AssetScanResult
        {
            SourceFile = filePath,
            References = references,
            Warnings = warnings,
            EntityCount = walker.EntityCount,
            BrushFaceCount = faceMaterials.Count,
            EmbeddedFiles = embedded,
        };
    }

    /// <summary>
    /// Разбирает lump ENTITIES. Это последовательность безымянных блоков <c>{ … }</c>,
    /// поэтому текст оборачивается в корень; если парсер не принимает блоки без имени,
    /// имена подставляются перед разбором.
    /// </summary>
    private static KVObject? ParseEntityLump(string text, List<string> warnings, string fileName)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var serializer = KVSerializer.Create(KVSerializationFormat.KeyValues1Text);

        foreach (var candidate in new[] { text, NameTopLevelBlocks(text) })
        {
            try
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes($"entities\n{{\n{candidate}\n}}\n"));
                return serializer.Deserialize(stream, KVSerializerOptions.DefaultOptions).Root;
            }
            catch (Exception ex) when (ex is KeyValueException or FormatException)
            {
                // Пробуем следующий вариант; если не выйдет ни один — сообщим ниже.
            }
        }

        warnings.Add($"{fileName}: не удалось разобрать lump ENTITIES — сущности пропущены.");
        return null;
    }

    /// <summary>Проставляет имя <c>entity</c> безымянным блокам верхнего уровня.</summary>
    private static string NameTopLevelBlocks(string text)
        => TopLevelBlockRegex().Replace(text, "\"entity\"\n{");

    [GeneratedRegex(@"^\{", RegexOptions.Multiline)]
    private static partial Regex TopLevelBlockRegex();

    /// <summary>Достаёт имена материалов из TEXDATA через строковую таблицу.</summary>
    private static List<string> ReadTexDataMaterials(BspFile bsp, List<string> warnings, string fileName)
    {
        var texData = bsp.ReadLump(BspLumpType.TexData);
        var stringTable = bsp.ReadLump(BspLumpType.TexDataStringTable);
        var stringData = bsp.ReadLump(BspLumpType.TexDataStringData);

        if (texData.Length == 0 || stringTable.Length == 0 || stringData.Length == 0)
        {
            warnings.Add($"{fileName}: нет lump TEXDATA — материалы граней не прочитаны.");
            return [];
        }

        var textureCount = texData.Length / TexDataStride;
        var stringCount = stringTable.Length / sizeof(int);

        if (texData.Length % TexDataStride != 0)
        {
            warnings.Add($"{fileName}: размер TEXDATA не кратен {TexDataStride} — часть записей пропущена.");
        }

        var materials = new List<string>(textureCount);

        for (var i = 0; i < textureCount; i++)
        {
            var nameIndex = BinaryPrimitives.ReadInt32LittleEndian(
                texData.AsSpan((i * TexDataStride) + TexDataNameIndexOffset, sizeof(int)));

            if (nameIndex < 0 || nameIndex >= stringCount)
            {
                continue;
            }

            var offset = BinaryPrimitives.ReadInt32LittleEndian(stringTable.AsSpan(nameIndex * sizeof(int), sizeof(int)));
            if (offset < 0 || offset >= stringData.Length)
            {
                continue;
            }

            var end = Array.IndexOf(stringData, (byte)0, offset);
            var length = (end < 0 ? stringData.Length : end) - offset;

            if (length > 0)
            {
                materials.Add(Encoding.UTF8.GetString(stringData, offset, length));
            }
        }

        return materials;
    }

    /// <summary>
    /// Ищет имена материалов в lump OVERLAYS.
    /// </summary>
    /// <remarks>
    /// Структура <c>overlay_t</c> менялась между версиями BSP, поэтому вместо разбора по смещениям
    /// берутся строки в фиксированных полях, похожие на материал: <c>materials/…vmt</c>.
    /// </remarks>
    private static IEnumerable<string> ReadOverlayMaterials(BspFile bsp)
    {
        var overlays = bsp.ReadLump(BspLumpType.Overlays);
        if (overlays.Length == 0)
        {
            yield break;
        }

        foreach (var text in ExtractPrintableStrings(overlays))
        {
            if (text.StartsWith("materials/", StringComparison.OrdinalIgnoreCase)
                && text.EndsWith(".vmt", StringComparison.OrdinalIgnoreCase))
            {
                yield return text;
            }
        }
    }

    /// <summary>Список файлов, уже лежащих в LUMP_PAKFILE.</summary>
    private static List<string> ReadPakFileEntries(BspFile bsp, List<string> warnings, string fileName)
    {
        if (!bsp.HasLump(BspLumpType.PakFile))
        {
            return [];
        }

        try
        {
            using var lump = bsp.OpenLump(BspLumpType.PakFile);
            using var archive = new ZipArchive(lump, ZipArchiveMode.Read, leaveOpen: false);

            var entries = new List<string>(archive.Entries.Count);
            foreach (var entry in archive.Entries)
            {
                if (!string.IsNullOrWhiteSpace(entry.FullName) && !entry.FullName.EndsWith('/'))
                {
                    entries.Add(AssetItem.Normalize(entry.FullName));
                }
            }

            return entries;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
        {
            warnings.Add($"{fileName}: LUMP_PAKFILE повреждён ({ex.GetType().Name}) — список встроенных файлов недоступен.");
            return [];
        }
    }

    /// <summary>Вытаскивает печатаемые строки с нулевым разделителем (для полей фиксированной длины).</summary>
    private static IEnumerable<string> ExtractPrintableStrings(byte[] data)
    {
        var start = -1;

        for (var i = 0; i < data.Length; i++)
        {
            var value = data[i];

            if (value == 0)
            {
                if (start >= 0)
                {
                    yield return Encoding.ASCII.GetString(data, start, i - start);
                    start = -1;
                }

                continue;
            }

            if (value is >= 0x20 and < 0x7F)
            {
                if (start < 0)
                {
                    start = i;
                }
            }
            else
            {
                start = -1;
            }
        }

        if (start >= 0)
        {
            yield return Encoding.ASCII.GetString(data, start, data.Length - start);
        }
    }
}