namespace GModAssetPacker.Core.Scanners.Bsp;

/// <summary>
/// Поток, читающий только заданный участок другого потока.
/// </summary>
/// <remarks>
/// LUMP_PAKFILE бывает в сотни мегабайт, и копировать его в память ради списка файлов нельзя.
/// ZipArchive умеет читать оглавление архива с конца, поэтому ему достаточно seek-able окна
/// поверх исходного файла.
/// </remarks>
internal sealed class SubStream : Stream
{
    private readonly Stream _baseStream;
    private readonly long _start;
    private readonly long _length;
    private long _position;

    public SubStream(Stream baseStream, long start, long length)
    {
        ArgumentNullException.ThrowIfNull(baseStream);

        if (start < 0 || length < 0 || start + length > baseStream.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(length), "Участок выходит за границы файла.");
        }

        _baseStream = baseStream;
        _start = start;
        _length = length;
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override int Read(Span<byte> buffer)
    {
        var remaining = _length - _position;
        if (remaining <= 0)
        {
            return 0;
        }

        if (buffer.Length > remaining)
        {
            buffer = buffer[..(int)remaining];
        }

        _baseStream.Position = _start + _position;
        var read = _baseStream.Read(buffer);
        _position += read;
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };

        if (target < 0 || target > _length)
        {
            throw new IOException("Попытка выйти за границы участка файла.");
        }

        _position = target;
        return _position;
    }

    public override void Flush()
    {
        // Только чтение.
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}