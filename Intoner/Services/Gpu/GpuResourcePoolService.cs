using SharpDX.Direct3D11;
using D3D11Buffer = SharpDX.Direct3D11.Buffer;

namespace Intoner.Services.Gpu;

internal readonly record struct StructuredBufferPoolKey(
    nint DevicePointer,
    int ElementCount,
    int ElementStride,
    BindFlags BindFlags);

internal readonly record struct Texture2DPoolKey(
    nint DevicePointer,
    int Width,
    int Height,
    int MipLevels,
    int ArraySize,
    SharpDX.DXGI.Format Format,
    ResourceUsage Usage,
    BindFlags BindFlags,
    CpuAccessFlags CpuAccessFlags,
    ResourceOptionFlags OptionFlags,
    int SampleCount,
    int SampleQuality);

internal readonly record struct ReadbackRingKey(nint DevicePointer, int SizeInBytes, int RingSize);

public sealed class PooledStructuredBuffer : IDisposable
{
    internal StructuredBufferPoolKey Key { get; }
    public D3D11Buffer Buffer { get; }
    public ShaderResourceView? ShaderResourceView { get; }
    public UnorderedAccessView? UnorderedAccessView { get; }

    internal PooledStructuredBuffer(Device device, int elementCount, int elementStride, BindFlags bindFlags)
    {
        if (elementCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(elementCount));
        }

        if (elementStride <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(elementStride));
        }

        Key = new StructuredBufferPoolKey(device.NativePointer, elementCount, elementStride, bindFlags);
        Buffer = new D3D11Buffer(device, CreateStructuredBufferDescription(elementCount, elementStride, bindFlags));

        try
        {
            if ((bindFlags & BindFlags.ShaderResource) != BindFlags.None)
            {
                ShaderResourceView = new ShaderResourceView(device, Buffer);
            }

            if ((bindFlags & BindFlags.UnorderedAccess) != BindFlags.None)
            {
                UnorderedAccessView = new UnorderedAccessView(device, Buffer);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        UnorderedAccessView?.Dispose();
        ShaderResourceView?.Dispose();
        Buffer.Dispose();
    }

    private static BufferDescription CreateStructuredBufferDescription(int elementCount, int elementStride, BindFlags bindFlags)
    {
        var sizeInBytes = checked(elementCount * elementStride);
        return new BufferDescription
        {
            SizeInBytes = sizeInBytes,
            Usage = ResourceUsage.Default,
            BindFlags = bindFlags,
            CpuAccessFlags = CpuAccessFlags.None,
            OptionFlags = ResourceOptionFlags.BufferStructured,
            StructureByteStride = elementStride,
        };
    }
}

public sealed class PooledTexture2D : IDisposable
{
    internal Texture2DPoolKey Key { get; }
    public Texture2D Texture { get; }

    internal PooledTexture2D(Device device, in Texture2DDescription description)
    {
        Key = GpuResourcePoolService.CreateTexture2DPoolKey(device.NativePointer, description);
        Texture = new Texture2D(device, description);
    }

    public void Dispose()
        => Texture.Dispose();
}

internal sealed class ReadbackBufferRing : IDisposable
{
    private readonly D3D11Buffer[] _buffers;
    private int _nextIndex;

    public ReadbackBufferRing(Device device, int sizeInBytes, int ringSize)
    {
        var description = new BufferDescription
        {
            SizeInBytes = sizeInBytes,
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CpuAccessFlags = CpuAccessFlags.Read,
            OptionFlags = ResourceOptionFlags.None,
            StructureByteStride = 0,
        };

        _buffers = new D3D11Buffer[ringSize];
        try
        {
            for (int i = 0; i < _buffers.Length; i++)
                _buffers[i] = new D3D11Buffer(device, description);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public D3D11Buffer Rent()
    {
        var buffer = _buffers[_nextIndex];
        _nextIndex = (_nextIndex + 1) % _buffers.Length;
        return buffer;
    }

    public void Dispose()
    {
        foreach (var buffer in _buffers)
            buffer?.Dispose();
    }
}

public sealed class GpuResourcePoolService : IDisposable
{
    private const int MaxItemsPerBucket = 4;
    private const int DefaultReadbackRingSize = 3;

    private readonly Lock _sync = new();
    private readonly Dictionary<StructuredBufferPoolKey, Stack<PooledStructuredBuffer>> _structuredBuffers = new();
    private readonly Dictionary<Texture2DPoolKey, Stack<PooledTexture2D>> _textures = new();
    private readonly Dictionary<ReadbackRingKey, ReadbackBufferRing> _readbackRings = new();

    private bool _disposed;

    public PooledStructuredBuffer RentStructuredBuffer(Device device, int pixelCount, BindFlags bindFlags)
        => RentStructuredBuffer(device, pixelCount, sizeof(uint), bindFlags);

    public PooledStructuredBuffer RentStructuredBuffer(Device device, int elementCount, int elementStride, BindFlags bindFlags)
    {
        var key = new StructuredBufferPoolKey(device.NativePointer, elementCount, elementStride, bindFlags);
        return TryRent(_structuredBuffers, key) ?? new PooledStructuredBuffer(device, elementCount, elementStride, bindFlags);
    }

    public void ReturnStructuredBuffer(PooledStructuredBuffer? buffer)
    {
        if (buffer is not null)
            Return(_structuredBuffers, buffer.Key, buffer);
    }

    public PooledTexture2D RentTexture2D(Device device, in Texture2DDescription description)
        => TryRent(_textures, CreateTexture2DPoolKey(device.NativePointer, description)) ?? new PooledTexture2D(device, description);

    public void ReturnTexture2D(PooledTexture2D? texture)
    {
        if (texture is not null)
            Return(_textures, texture.Key, texture);
    }

    private T? TryRent<TKey, T>(Dictionary<TKey, Stack<T>> buckets, TKey key) where TKey : notnull where T : class
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return buckets.TryGetValue(key, out var bucket) && bucket.TryPop(out T? item) ? item : null;
        }
    }

    private void Return<TKey, T>(Dictionary<TKey, Stack<T>> buckets, TKey key, T item) where TKey : notnull where T : IDisposable
    {
        lock (_sync)
        {
            if (!_disposed)
            {
                if (!buckets.TryGetValue(key, out var bucket))
                {
                    bucket = new(MaxItemsPerBucket);
                    buckets.Add(key, bucket);
                }

                if (bucket.Count < MaxItemsPerBucket)
                {
                    bucket.Push(item);
                    return;
                }
            }
        }

        item.Dispose();
    }

    public D3D11Buffer RentReadbackBufferFromRing(Device device, int sizeInBytes, int ringSize = DefaultReadbackRingSize)
    {
        ringSize = Math.Max(1, ringSize);
        var key = new ReadbackRingKey(device.NativePointer, sizeInBytes, ringSize);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (!_readbackRings.TryGetValue(key, out var ring))
            {
                ring = new ReadbackBufferRing(device, sizeInBytes, ringSize);
                _readbackRings[key] = ring;
            }

            return ring.Rent();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            _disposed = true;
        }

        DisposeBuckets(_structuredBuffers);
        DisposeBuckets(_textures);
        foreach (var ring in _readbackRings.Values)
            ring.Dispose();
        _readbackRings.Clear();
    }

    private static void DisposeBuckets<TKey, T>(Dictionary<TKey, Stack<T>> buckets) where TKey : notnull where T : IDisposable
    {
        foreach (var bucket in buckets.Values)
            foreach (T item in bucket)
                item.Dispose();

        buckets.Clear();
    }

    internal static Texture2DPoolKey CreateTexture2DPoolKey(nint devicePointer, in Texture2DDescription description)
        => new(
            devicePointer,
            description.Width,
            description.Height,
            description.MipLevels,
            description.ArraySize,
            description.Format,
            description.Usage,
            description.BindFlags,
            description.CpuAccessFlags,
            description.OptionFlags,
            description.SampleDescription.Count,
            description.SampleDescription.Quality);
}
