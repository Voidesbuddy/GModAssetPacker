using GModAssetPacker.Core.Models;

namespace GModAssetPacker.Core.Scanners;

/// <summary>Этап сканирования — используется и для прогресса, и для строки состояния.</summary>
/// <param name="Stage">Что происходит прямо сейчас.</param>
/// <param name="Processed">Сколько единиц работы пройдено.</param>
/// <param name="Total">Сколько всего (0 — количество неизвестно, прогресс неопределённый).</param>
/// <param name="Detail">Необязательная подробность: имя сущности, путь к файлу.</param>
public readonly record struct ScanProgress(string Stage, int Processed, int Total, string? Detail = null)
{
    /// <summary>Прогресс в процентах либо <see langword="null"/>, если общее количество неизвестно.</summary>
    public double? Percent => Total > 0 ? Processed * 100.0 / Total : null;
}

/// <summary>Результат разбора карты: все найденные ссылки и всё, что пошло не так.</summary>
public sealed class AssetScanResult
{
    /// <summary>Найденные ссылки на ассеты (с повторами — их склеивает <see cref="AssetCollector"/>).</summary>
    public required IReadOnlyList<AssetReference> References { get; init; }

    /// <summary>Некритичные замечания: неизвестный класс, битая ссылка, подозрительное значение.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Сколько сущностей разобрано.</summary>
    public int EntityCount { get; init; }

    /// <summary>Сколько граней брашей обработано (только для VMF).</summary>
    public int BrushFaceCount { get; init; }

    /// <summary>
    /// Файлы, уже встроенные в карту (LUMP_PAKFILE), в каноническом виде путей.
    /// Нужны, чтобы не упаковывать второй раз то, что уже лежит внутри <c>.bsp</c>.
    /// </summary>
    public IReadOnlyList<string> EmbeddedFiles { get; init; } = [];

    /// <summary>Что за файл разбирали.</summary>
    public required string SourceFile { get; init; }
}

/// <summary>Что умеет любой сканер карты (.vmf или .bsp).</summary>
public interface IAssetScanner
{
    /// <summary>Человекочитаемое имя формата.</summary>
    string Name { get; }

    /// <summary>Подходит ли сканер для этого файла (по расширению).</summary>
    bool CanScan(string filePath);

    /// <summary>
    /// Разбирает карту и возвращает ссылки на ассеты.
    /// Операция длительная, поэтому обязана уважать <paramref name="cancellationToken"/>.
    /// </summary>
    Task<AssetScanResult> ScanAsync(
        string filePath,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
