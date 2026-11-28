using System.Buffers;

namespace Intoner.Objects.Assets;

/// <summary> reads a standard resource through its native block table </summary>
internal sealed class SqpackStandardFileStream : Stream
{
    private const int CachedBlockCount = 4;
    private readonly CancellationToken _cancellationToken;
    private readonly CachedBlock[] _cache;
    private SqpackAssetReader.StandardResource _resource;
    private long _age;
    private int _lastBlock = -1;
    private int _position;
    private bool _disposed;

    public SqpackStandardFileStream(SqpackBinaryReader reader, SqpackAssetReader.FileHeader header, CancellationToken cancellationToken)
    {
        _cancellationToken = cancellationToken;
        _resource = new(reader, header, cancellationToken, seekable: true);
        try
        {
            _cache = ArrayPool<CachedBlock>.Shared.Rent(CachedBlockCount);
        }
        catch
        {
            _resource.Dispose();
            throw;
        }
    }

    public override bool CanRead => !_disposed;
    public override bool CanSeek => !_disposed;
    public override bool CanWrite => false;
    public override long Length
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _resource.Length;
        }
    }

    public override long Position
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _position;
        }
        set => Seek(value, SeekOrigin.Begin);
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> buffer)
        => Read(buffer, cacheWholeBlocks: true);

    internal int ReadPrefix(Span<byte> buffer)
    {
        Position = 0;
        return Read(buffer, cacheWholeBlocks: false);
    }

    private int Read(Span<byte> buffer, bool cacheWholeBlocks)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _cancellationToken.ThrowIfCancellationRequested();
        int length = Math.Min(buffer.Length, _resource.Length - _position);
        ReadOnlySpan<int> starts = _resource.BlockStarts;
        int written = 0;
        while (written < length)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            int index = FindBlock(starts);
            int blockSize = starts[index + 1] - starts[index];
            int skip = _position - starts[index];
            int count = Math.Min(blockSize - skip, length - written);
            Span<byte> destination = buffer.Slice(written, count);

            int slot = 0;
            bool cached = false;
            for (int item = 0; item < CachedBlockCount; ++item)
            {
                if (_cache[item].Bytes is not null && _cache[item].Index == index)
                {
                    slot = item;
                    cached = true;
                    break;
                }

                if (_cache[item].Age < _cache[slot].Age)
                {
                    slot = item;
                }
            }

            ref CachedBlock cache = ref _cache[slot];

            if (cached && skip + count <= cache.Length)
            {
                cache.Age = ++_age;
                cache.Bytes.AsSpan(skip, count).CopyTo(destination);
            }
            else if (!cached && skip == 0 && count == blockSize)
            {
                _resource.ReadBlock(index, 0, destination);
            }
            else
            {
                int decodedLength = cacheWholeBlocks ? blockSize : skip + count;
                int decoded = cached ? cache.Length : 0;

                if (cache.Bytes is null || cache.Bytes.Length < decodedLength)
                {
                    byte[] replacement = ArrayPool<byte>.Shared.Rent(decodedLength);

                    if (cache.Bytes is not null)
                    {
                        cache.Bytes.AsSpan(0, decoded).CopyTo(replacement);
                        ArrayPool<byte>.Shared.Return(cache.Bytes);
                    }

                    cache.Bytes = replacement;
                }

                cache.Index = -1;
                _resource.ReadBlock(index, decoded, cache.Bytes.AsSpan(decoded, decodedLength - decoded));
                cache.Index = index;
                cache.Length = decodedLength;
                cache.Age = ++_age;
                cache.Bytes.AsSpan(skip, count).CopyTo(destination);
            }

            _lastBlock = index;
            written += count;
            _position += count;
        }

        return written;
    }

    public override int ReadByte()
    {
        Span<byte> value = stackalloc byte[1];
        return Read(value) == 0 ? -1 : value[0];
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => checked(_position + offset),
            SeekOrigin.End => checked(_resource.Length + offset),
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };

        if (position < 0 || position > _resource.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }

        _position = (int)position;
        return position;
    }

    private int FindBlock(ReadOnlySpan<int> starts)
    {
        if (_lastBlock >= 0 && _position >= starts[_lastBlock] && _position < starts[_lastBlock + 1])
        {
            return _lastBlock;
        }

        int first = 0;
        int last = starts.Length - 1;
        while (first < last)
        {
            int middle = first + (last - first) / 2;

            if (starts[middle + 1] <= _position)
            {
                first = middle + 1;
            }
            else
            {
                last = middle;
            }
        }

        return first;
    }

    public override void Flush()
        => ObjectDisposedException.ThrowIf(_disposed, this);

    public override void SetLength(long value)
        => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count)
        => throw new NotSupportedException();

    private struct CachedBlock
    {
        public int Index;
        public int Length;
        public long Age;
        public byte[]? Bytes;
    }

    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;
            for (int index = 0; index < CachedBlockCount; ++index)
            {
                if (_cache[index].Bytes is { } bytes)
                {
                    ArrayPool<byte>.Shared.Return(bytes);
                }
            }

            ArrayPool<CachedBlock>.Shared.Return(_cache, clearArray: true);
            _resource.Dispose();
        }

        base.Dispose(disposing);
    }
}
