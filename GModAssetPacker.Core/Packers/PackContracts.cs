using GModAssetPacker.Core.Models;

namespace GModAssetPacker.Core.Packers;

/// <summary>Ассет, подготовленный к записи: модель для отчёта и способ прочитать содержимое.</summary>
/// <param name="Asset">Ассет из списка карты.</param>
/// <param name="OpenRead">Открывает содержимое: файл на диске или запись внутри VPK.</param>
public sealed record PackSource(AssetItem Asset, Func<Stream> OpenRead);

/// <summary>Отчёт о ходе упаковки.</summary>
/// <param name="Stage">Что происходит.</param>
/// <param name="Processed">Сколько файлов обработано.</param>
/// <param name="Total">Сколько всего.</param>
/// <param name="Detail">Имя текущего файла.</param>
public readonly record struct PackProgress(string Stage, int Processed, int Total, string? Detail)
{
    /// <summary>Прогресс в процентах.</summary>
    public double Percent => Total > 0 ? Processed * 100.0 / Total : 0;
}

/// <summary>Итог упаковки.</summary>
public sealed class PackResult
{
    /// <summary>Куда записан результат: папка аддона или файл карты.</summary>
    public required string OutputPath { get; init; }

    /// <summary>Сколько файлов записано.</summary>
    public int WrittenCount { get; init; }

    /// <summary>Сколько пропущено (уже было на месте).</summary>
    public int SkippedCount { get; init; }

    /// <summary>Сколько не удалось записать.</summary>
    public int FailedCount { get; init; }

    /// <summary>Сколько байт записано.</summary>
    public long BytesWritten { get; init; }

    /// <summary>Пути записанных файлов внутри игры.</summary>
    public IReadOnlyList<string> WrittenFiles { get; init; } = [];

    /// <summary>Проблемы, которые не прервали упаковку.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Короткая сводка для строки состояния.</summary>
    public string Summary
        => $"Записано: {WrittenCount}, пропущено: {SkippedCount}, ошибок: {FailedCount}, объём: {FormatSize(BytesWritten)}";

    /// <summary>Человекочитаемый размер.</summary>
    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} Б",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} КБ",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.##} МБ",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} ГБ",
    };
}