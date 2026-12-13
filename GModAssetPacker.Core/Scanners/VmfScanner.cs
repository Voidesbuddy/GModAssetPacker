using System.Text;
using GModAssetPacker.Core.Models;
using ValveKeyValue;

namespace GModAssetPacker.Core.Scanners;

/// <summary>
/// Разбирает исходник карты (<c>.vmf</c>) и собирает ссылки на кастомные ассеты.
/// </summary>
/// <remarks>
/// Чтение и разбор KeyValues делегированы <see cref="KVSerializer"/> из ValveKeyValue — тому же
/// парсеру, что использует ValveResourceFormat. Своей остаётся логика «какой ключ какой ассет
/// означает» (см. <see cref="AssetReferenceRules"/>) и обход дерева (см. <see cref="KeyValuesAssetWalker"/>).
/// </remarks>
public sealed class VmfScanner(AssetOrigin origin = AssetOrigin.Vmf) : IAssetScanner
{
    /// <inheritdoc />
    public string Name => "VMF";

    /// <inheritdoc />
    public bool CanScan(string filePath)
        => Path.GetExtension(filePath).Equals(".vmf", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public async Task<AssetScanResult> ScanAsync(
        string filePath,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("Исходник карты не найден.", filePath);
        }

        var fileName = Path.GetFileName(filePath);
        progress?.Report(new ScanProgress("Чтение .vmf", 0, 0, fileName));

        // Файл читаем асинхронно, а разбор KeyValues (синхронный и CPU-ёмкий) уводим на пул потоков:
        // UI-поток не должен ждать ни диск, ни парсер.
        var text = await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false);

        var walker = await Task.Run(
            () =>
            {
                var serializer = KVSerializer.Create(KVSerializationFormat.KeyValues1Text);
                KVDocument document = serializer.Deserialize(
                    BuildStream(text),
                    KVSerializerOptions.DefaultOptions);

                var result = new KeyValuesAssetWalker(origin, progress, cancellationToken);
                result.Run(document.Root);
                return result;
            },
            cancellationToken).ConfigureAwait(false);

        walker.EnsureWorldPresent(fileName);
        progress?.Report(new ScanProgress("Готово", 1, 1, fileName));

        return new AssetScanResult
        {
            SourceFile = filePath,
            References = walker.References,
            Warnings = walker.Warnings,
            EntityCount = walker.EntityCount,
            BrushFaceCount = walker.BrushFaceCount,
        };
    }

    /// <summary>
    /// Оборачивает текст VMF в синтетический корневой блок.
    /// </summary>
    /// <remarks>
    /// VMF — это последовательность блоков верхнего уровня (<c>versioninfo</c>, <c>visgroups</c>,
    /// <c>world</c>, затем сколько угодно <c>entity</c>), то есть несколько «корней» сразу.
    /// ValveKeyValue такое не принимает («documents with multiple root objects are not supported»),
    /// поэтому файл оборачивается в один блок <c>vmf</c> — структура внутри не меняется.
    /// BOM срезается: иначе он прилипнет к имени первого ключа.
    /// </remarks>
    private static MemoryStream BuildStream(string text)
    {
        var body = text.AsSpan().TrimStart('\uFEFF');
        var wrapped = string.Concat("vmf\n{\n", body, "\n}\n");

        return new MemoryStream(Encoding.UTF8.GetBytes(wrapped), writable: false);
    }
}
