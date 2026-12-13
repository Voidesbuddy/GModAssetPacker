using GModAssetPacker.Core.Models;

namespace GModAssetPacker.Core.Scanners;

/// <summary>Итог разбора карты: подробности формата плюс готовый список уникальных ассетов.</summary>
/// <param name="Result">Что нашёл сканер формата.</param>
/// <param name="Assets">Уникальные ассеты, склеенные по каноническому пути.</param>
public readonly record struct MapScanOutcome(AssetScanResult Result, IReadOnlyList<AssetItem> Assets);

/// <summary>
/// Фасад разбора карты: выбирает сканер по расширению файла и склеивает результат.
/// </summary>
/// <remarks>
/// UI общается только с этим классом — ему не нужно знать, VMF перед ним или BSP.
/// </remarks>
public sealed class MapScanner
{
    private readonly IAssetScanner[] _scanners;

    /// <summary>Создаёт сканер со стандартным набором форматов.</summary>
    public MapScanner()
        : this(new VmfScanner(), new BspScanner())
    {
    }

    /// <summary>Создаёт сканер с произвольным набором форматов (удобно для тестов).</summary>
    public MapScanner(params IAssetScanner[] scanners)
    {
        ArgumentNullException.ThrowIfNull(scanners);
        _scanners = scanners.Length > 0 ? scanners : throw new ArgumentException("Нужен хотя бы один сканер.", nameof(scanners));
    }

    /// <summary>Доступные форматы — для подсказки в интерфейсе.</summary>
    public IEnumerable<string> SupportedFormats => _scanners.Select(static s => s.Name);

    /// <summary>Поддерживается ли этот файл хоть одним сканером.</summary>
    public bool CanScan(string filePath)
        => _scanners.Any(scanner => scanner.CanScan(filePath));

    /// <summary>
    /// Разбирает карту. Если формат не поддержан — <see cref="NotSupportedException"/>.
    /// </summary>
    public async Task<MapScanOutcome> ScanAsync(
        string filePath,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var scanner = _scanners.FirstOrDefault(s => s.CanScan(filePath))
            ?? throw new NotSupportedException(
                $"Формат файла «{Path.GetFileName(filePath)}» не поддерживается. Ожидается: "
                + string.Join(", ", _scanners.Select(static s => "." + s.Name.ToLowerInvariant())) + ".");

        var result = await scanner.ScanAsync(filePath, progress, cancellationToken).ConfigureAwait(false);
        var assets = await Task.Run(() => AssetCollector.Collect(result), cancellationToken).ConfigureAwait(false);

        return new MapScanOutcome(result, assets);
    }
}