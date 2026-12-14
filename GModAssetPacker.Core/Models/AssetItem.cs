using System.IO;

namespace GModAssetPacker.Core.Models;

/// <summary>
/// Один ассет, на который ссылается карта: материал, текстура, модель, звук и т. д.
/// </summary>
/// <remarks>
/// Пути внутри Source Engine всегда относительны корня игры и регистронезависимы, поэтому
/// <see cref="LogicalPath"/> нормализуется к нижнему регистру с прямыми слэшами.
/// Класс изменяемый и «наблюдаемый»: сканер и упаковщик обновляют состояние, а UI подписан на изменения.
/// </remarks>
public sealed class AssetItem : ObservableModelBase
{
    /// <summary>Путь внутри игры, например <c>materials/models/props_c17/canister01a.vmt</c>.</summary>
    public required string LogicalPath
    {
        get;
        init => field = Normalize(value);
    }

    /// <summary>Категория ассета.</summary>
    public AssetType Type { get; init; } = AssetType.Unknown;

    /// <summary>Откуда пришла ссылка (VMF, BSP или добавлено вручную).</summary>
    public AssetOrigin Origin { get; init; } = AssetOrigin.Unknown;

    /// <summary>Карты/файлы, которые ссылаются на ассет (для отчёта «кто требует»).</summary>
    public IReadOnlyList<string> ReferencedBy { get; init; } = [];

    /// <summary>Абсолютный путь к найденному файлу: loose-файл или распакованный из VPK.</summary>
    public string? SourceFile
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsOnDisk));
        }
    }

    /// <summary>Текущее состояние обработки.</summary>
    public AssetStatus Status
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(IsSuccess));
            OnPropertyChanged(nameof(IsProblem));
        }
    }

    /// <summary>Размер файла в байтах (0, пока файл не найден).</summary>
    public long SizeBytes
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeText));
        }
    }

    /// <summary>Контейнер, в который ассет попал: <c>addon</c>, имя VPK или <c>bsp</c>.</summary>
    public string? Container
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Текст ошибки, если ассет не удалось прочитать или записать.</summary>
    public string? ErrorMessage
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsProblem));
        }
    }

    /// <summary>
    /// Пометка о неточном совпадении: файл нашли по имени, а не по пути из карты.
    /// </summary>
    public string? MatchNote
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SourceText));
        }
    }

    /// <summary>Настоящий путь файла, когда он отличается от записанного в карте.</summary>
    public string? ActualPath
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SourceText));
        }
    }

    /// <summary>Имя файла без пути — для колонки «Файл».</summary>
    public string FileName => Path.GetFileName(LogicalPath);

    /// <summary>Каталог внутри игры — для группировки и колонки «Путь».</summary>
    public string Directory => Path.GetDirectoryName(LogicalPath)?.Replace('\\', '/') ?? string.Empty;

    /// <summary>Расширение без точки (в нижнем регистре).</summary>
    public string Extension => Path.GetExtension(LogicalPath).TrimStart('.');

    /// <summary>Локализованное имя состояния — удобно биндить без конвертеров.</summary>
    public string StatusText => Status.ToDisplayName();

    /// <summary>Локализованное имя типа ассета («Материал», «Модель», …).</summary>
    public string TypeText => Type.ToDisplayName();

    /// <summary>Короткий код типа для колонки таблицы (VMT, VTF, MDL…).</summary>
    public string TypeCode => Type.ToShortName();

    /// <summary>Источник ссылки в читаемом виде (VMF, BSP, Вручную).</summary>
    public string OriginText => Origin.ToDisplayName();

    /// <summary>
    /// Колонка «Источник»: откуда ссылка и где нашёлся файл.
    /// Если путь в карте и на диске разошлись, это видно прямо в таблице.
    /// </summary>
    public string SourceText
    {
        get
        {
            var text = OriginText;

            if (!string.IsNullOrEmpty(Container))
            {
                text += $" · {Container}";
            }

            if (!string.IsNullOrEmpty(MatchNote))
            {
                text += $" · {MatchNote}";
            }

            return text;
        }
    }

    /// <summary>Человекочитаемый размер файла.</summary>
    public string SizeText => SizeBytes switch
    {
        <= 0 => "—",
        < 1024 => $"{SizeBytes} Б",
        < 1024 * 1024 => $"{SizeBytes / 1024.0:0.#} КБ",
        < 1024L * 1024 * 1024 => $"{SizeBytes / (1024.0 * 1024):0.##} МБ",
        _ => $"{SizeBytes / (1024.0 * 1024 * 1024):0.##} ГБ",
    };

    /// <summary>Файл найден и лежит на диске.</summary>
    public bool IsOnDisk => !string.IsNullOrEmpty(SourceFile) && File.Exists(SourceFile);

    /// <summary>Ассет обработан успешно.</summary>
    public bool IsSuccess => Status.IsSuccess();

    /// <summary>Ассет требует внимания (не найден или ошибка).</summary>
    public bool IsProblem => Status.IsProblem() || ErrorMessage is not null;

    /// <summary>Приводит игровой путь к каноническому виду: прямые слэши, нижний регистр, без ведущего слэша.</summary>
    public static string Normalize(string? path)
        => string.IsNullOrWhiteSpace(path)
            ? string.Empty
            : path.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();

    public override string ToString() => $"{Type.ToShortName()} {LogicalPath} [{Status}]";
}
