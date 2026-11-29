using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace InstallerStub;

/// <summary>
/// Поток только для чтения, ограниченный участком файла [start, start + length).
/// Позиция хранится внутри потока, а чтение идёт по абсолютному смещению (RandomAccess),
/// поэтому ZipArchive может свободно перематывать поток, не трогая позицию самого файла.
/// Файловый дескриптор потоку не принадлежит и им не закрывается.
/// </summary>
internal sealed class SubStream : Stream
{
    private readonly SafeFileHandle _handle;
    private readonly long _start;
    private readonly long _length;
    private long _position;

    public SubStream(SafeFileHandle handle, long start, long length)
    {
        _handle = handle;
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

    public override void Flush()
    {
        // Запись не поддерживается — сбрасывать нечего
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        long remaining = _length - _position;
        if (remaining <= 0 || buffer.IsEmpty)
            return 0;

        if (buffer.Length > remaining)
            buffer = buffer.Slice(0, (int)remaining);

        int read = RandomAccess.Read(_handle, buffer, _start + _position);
        _position += read;
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };

        if (target < 0)
            throw new IOException("Попытка установить позицию перед началом потока.");

        _position = target;
        return _position;
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
