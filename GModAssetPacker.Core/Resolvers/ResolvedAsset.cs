namespace GModAssetPacker.Core.Resolvers;

/// <summary>
/// Один корень поиска — папка игры или аддона, в которой движок ищет ассеты.
/// </summary>
/// <param name="Root">Абсолютный путь к папке (например <c>…/GarrysMod/garrysmod</c>).</param>
/// <param name="Label">Подпись для интерфейса и отчёта: <c>garrysmod</c>, <c>hl2</c>, <c>addon: my_map</c>.</param>
/// <param name="IsStock">
/// Контент, который уже есть у любого игрока. Для таких корней стандартным считается то,
/// что лежит в VPK: Valve поставляет базовый контент архивами, а россыпь на диске — это
/// то, что пользователь распаковал или положил сам.
/// </param>
public sealed record GameSearchPath(string Root, string Label, bool IsStock = false);

/// <summary>Найденный файл ассета и способ его прочитать.</summary>
public sealed class ResolvedAsset
{
    private readonly Func<Stream> _openRead;

    internal ResolvedAsset(
        string logicalPath,
        string physicalPath,
        string container,
        long size,
        bool isStock,
        Func<Stream> openRead,
        string? matchNote = null,
        string? actualPath = null,
        string? identity = null)
    {
        LogicalPath = logicalPath;
        PhysicalPath = physicalPath;
        Container = container;
        Size = size;
        IsStock = isStock;
        MatchNote = matchNote;
        ActualPath = actualPath;
        Identity = identity ?? physicalPath;
        _openRead = openRead;
    }

    /// <summary>
    /// Устойчивый признак самого файла, а не пути, по которому его искали.
    /// </summary>
    /// <remarks>
    /// Один файл может быть найден и по точному пути, и по имени; без такого признака
    /// он попадал бы в список дважды под разными именами. Для записи внутри архива
    /// в признак входит и путь архива, и путь записи в нём.
    /// </remarks>
    public string Identity { get; }

    /// <summary>Путь внутри игры в каноническом виде.</summary>
    public string LogicalPath { get; }

    /// <summary>Файл на диске: сам ассет или VPK-архив, в котором он лежит.</summary>
    public string PhysicalPath { get; }

    /// <summary>Где именно найден: подпись корня поиска или имя VPK.</summary>
    public string Container { get; }

    /// <summary>Размер в байтах.</summary>
    public long Size { get; }

    /// <summary>Найден только в стандартном контенте игры — упаковывать не нужно.</summary>
    public bool IsStock { get; }

    /// <summary>
    /// Пометка о том, что файл найден не по точному пути, а по имени.
    /// Показывается пользователю: путь в карте и путь на диске могут отличаться.
    /// </summary>
    public string? MatchNote { get; }

    /// <summary>Настоящий путь файла, когда он отличается от записанного в карте.</summary>
    public string? ActualPath { get; }

    /// <summary>Открывает содержимое файла для чтения.</summary>
    public Stream OpenRead() => _openRead();
}