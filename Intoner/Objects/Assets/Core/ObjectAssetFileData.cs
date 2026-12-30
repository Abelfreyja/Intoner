using System.Buffers;

namespace Intoner.Objects.Assets;

/// <summary> file bytes and read status; dispose when parsing is complete </summary>
internal readonly struct ObjectAssetFileData : IDisposable
{
    private readonly byte[]? _bytes;
    private readonly IMemoryOwner<byte>? _owner;
    private readonly int _length;

    public ObjectAssetFileData(byte[]? data, bool isComplete)
    {
        _bytes = data;
        IsComplete = isComplete;
    }

    internal ObjectAssetFileData(IMemoryOwner<byte> owner, int length)
    {
        _owner = owner;
        _length = length;
        IsComplete = true;
    }

    public ReadOnlyMemory<byte>? Data => _owner is null ? _bytes?.AsMemory() : _owner.Memory[.._length];
    public bool IsComplete { get; }

    public (T? Value, bool Complete) Parse<T>(Func<ReadOnlyMemory<byte>, T?> parse, CancellationToken cancellationToken) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Data is not { } data)
            return (null, IsComplete);

        T? value;
        try
        {
            value = parse(data);
        }
        catch (Exception ex) when (ObjectAssetFileUtility.IsParseFailure(ex))
        {
            value = null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return (value, IsComplete && value != null);
    }

    public void Dispose()
        => _owner?.Dispose();
}
