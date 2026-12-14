namespace GModAssetPacker.Core.Resolvers;

/// <summary>Архив с ассетами: VPK или GMA. Позволяет резолверу не различать их.</summary>
public interface IAssetArchive : IDisposable
{
    /// <summary>Путь к файлу архива.</summary>
    string FilePath { get; }

    /// <summary>Сколько файлов внутри.</summary>
    int Count { get; }

    /// <summary>Есть ли файл в архиве.</summary>
    bool Contains(string logicalPath);

    /// <summary>Возвращает размер файла. <see langword="false"/>, если файла нет.</summary>
    bool TryGetSize(string logicalPath, out long size);

    /// <summary>Открывает файл для чтения.</summary>
    Stream OpenRead(string logicalPath);

    /// <summary>Перечисляет все записи архива.</summary>
    IEnumerable<ArchiveEntry> EnumerateEntries();
}

/// <summary>
/// Запись в архиве: путь внутри игры и размер.
/// </summary>
/// <param name="LogicalPath">Путь в нижнем регистре.</param>
/// <param name="Size">Размер в байтах.</param>
public readonly record struct ArchiveEntry(string LogicalPath, long Size);
