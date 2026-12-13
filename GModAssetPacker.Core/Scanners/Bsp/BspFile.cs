using System.Buffers.Binary;
using System.Text;

namespace GModAssetPacker.Core.Scanners.Bsp;

/// <summary>Запись в таблице lump'ов: где лежит участок данных и в каком он формате.</summary>
/// <param name="Offset">Смещение от начала файла.</param>
/// <param name="Length">Длина в байтах (0 — lump'а в файле нет).</param>
/// <param name="Version">Версия lump'а (у большинства 0).</param>
/// <param name="FourCC">Четырёхбайтовый идентификатор.</param>
public readonly record struct BspLump(int Offset, int Length, int Version, string FourCC)
{
    /// <summary>Данные в файле есть.</summary>
    public bool Exists => Length > 0;
}

/// <summary>
/// Чтение скомпилированной карты Source (<c>.bsp</c>).
/// </summary>
/// <remarks>
/// Формат: сигнатура «VBSP», версия, затем 64 записи по 16 байт — оглавление lump'ов.
/// Файл открывается один раз, данные читаются по требованию: карта с большим LUMP_PAKFILE
/// не копируется в память целиком.
/// </remarks>
public sealed class BspFile : IDisposable
{
    private const int MagicValue = 0x50534256; // "VBSP" в little-endian
    private const int LumpCount = 64;
    private const int LumpEntrySize = 16;
    private const int HeaderSize = 8 + (LumpCount * LumpEntrySize);

    private readonly FileStream _stream;
    private readonly BspLump[] _lumps = new BspLump[LumpCount];
    private bool _disposed;

    private BspFile(FileStream stream, string path, int version, long length)
    {
        _stream = stream;
        FilePath = path;
        Version = version;
        FileSize = length;
    }

    /// <summary>Путь к открытому файлу.</summary>
    public string FilePath { get; }

    /// <summary>Версия BSP (для Source это 19–22, у Garry's Mod обычно 20).</summary>
    public int Version { get; }

    /// <summary>Размер файла в байтах.</summary>
    public long FileSize { get; }

    /// <summary>Оглавление: все 64 записи, включая пустые.</summary>
    public IReadOnlyList<BspLump> Lumps => _lumps;

    /// <summary>
    /// Открывает карту и читает оглавление. Бросает <see cref="InvalidDataException"/>,
    /// если это не BSP или файл обрезан.
    /// </summary>
    public static BspFile Open(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, useAsync: false);

        try
        {
            if (stream.Length < HeaderSize)
            {
                throw new InvalidDataException($"Файл «{Path.GetFileName(filePath)}» слишком мал для BSP.");
            }

            Span<byte> header = stackalloc byte[HeaderSize];
            ReadExactly(stream, header);

            var magic = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (magic != MagicValue)
            {
                throw new InvalidDataException($"Файл «{Path.GetFileName(filePath)}» не является BSP (нет сигнатуры VBSP).");
            }

            var version = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
            var result = new BspFile(stream, filePath, version, stream.Length);

            for (var i = 0; i < LumpCount; i++)
            {
                var entry = header.Slice(8 + (i * LumpEntrySize), LumpEntrySize);
                var offset = BinaryPrimitives.ReadInt32LittleEndian(entry);
                var length = BinaryPrimitives.ReadInt32LittleEndian(entry[4..]);
                var lumpVersion = BinaryPrimitives.ReadInt32LittleEndian(entry[8..]);
                var fourCc = Encoding.ASCII.GetString(entry.Slice(12, 4)).TrimEnd('\0');

                // Битые оглавления встречаются в старых компиляторах: участок за пределами файла
                // считаем отсутствующим, а не падаем.
                if (offset < 0 || length < 0 || (long)offset + length > stream.Length)
                {
                    offset = 0;
                    length = 0;
                }

                result._lumps[i] = new BspLump(offset, length, lumpVersion, fourCc);
            }

            return result;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Есть ли lump в файле.</summary>
    public bool HasLump(BspLumpType type) => GetLump(type).Exists;

    /// <summary>Возвращает запись оглавления для lump'а.</summary>
    public BspLump GetLump(BspLumpType type)
    {
        var index = (int)type;
        return index >= 0 && index < LumpCount ? _lumps[index] : default;
    }

    /// <summary>Читает lump целиком в память. Для больших участков лучше <see cref="OpenLump"/>.</summary>
    public byte[] ReadLump(BspLumpType type)
    {
        var lump = GetLump(type);
        if (!lump.Exists)
        {
            return [];
        }

        var buffer = new byte[lump.Length];
        _stream.Position = lump.Offset;
        ReadExactly(_stream, buffer);
        return buffer;
    }

    /// <summary>
    /// Открывает lump как поток только для чтения — без копирования данных.
    /// Нужен для LUMP_PAKFILE, который может занимать сотни мегабайт.
    /// </summary>
    public Stream OpenLump(BspLumpType type)
    {
        var lump = GetLump(type);
        if (!lump.Exists)
        {
            return Stream.Null;
        }

        return new SubStream(_stream, lump.Offset, lump.Length);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stream.Dispose();
    }

    private static void ReadExactly(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer[total..]);
            if (read == 0)
            {
                throw new InvalidDataException("Неожиданный конец файла BSP.");
            }

            total += read;
        }
    }
}