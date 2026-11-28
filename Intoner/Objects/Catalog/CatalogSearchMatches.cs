using System.Buffers;
using System.Numerics;

namespace Intoner.Objects.Catalog;

/// <summary> a bitmap of catalog IDs, enumerated in catalog order </summary>
internal readonly ref struct CatalogSearchMatches
{
    private readonly ulong[] _buffer;
    public int Capacity { get; }
    public Span<ulong> Words { get; }

    public CatalogSearchMatches(int capacity)
    {
        Capacity = capacity;
        int wordCount = WordCount(capacity);
        _buffer = wordCount == 0 ? [] : ArrayPool<ulong>.Shared.Rent(wordCount);
        Words = _buffer.AsSpan(0, wordCount);
    }

    // the caller keeps ownership of a retained bitmap
    public CatalogSearchMatches(ulong[] words, int capacity)
    {
        _buffer = [];
        Capacity = capacity;
        Words = words.AsSpan(0, WordCount(capacity));
    }

    public void Dispose()
    {
        if (_buffer.Length != 0)
        {
            ArrayPool<ulong>.Shared.Return(_buffer);
        }
    }

    public static int WordCount(int items)
        => (int)(((uint)items + 63) >> 6);

    public void SetAll()
    {
        Words.Fill(ulong.MaxValue);
        if ((Capacity & 63) != 0)
        {
            Words[^1] = (1UL << (Capacity & 63)) - 1;
        }
    }

    public void Add(int id)
        => Words[id >> 6] |= 1UL << (id & 63);

    public void Intersect(ReadOnlySpan<ulong> other)
    {
        for (int i = 0; i < Words.Length; ++i)
        {
            Words[i] &= other[i];
        }
    }

    public int Count()
    {
        int count = 0;
        foreach (ulong word in Words)
        {
            count += BitOperations.PopCount(word);
        }

        return count;
    }

    public Enumerator GetEnumerator()
        => new(Words);

    public ref struct Enumerator(ReadOnlySpan<ulong> words)
    {
        private readonly ReadOnlySpan<ulong> _words = words;
        private int _next;
        private ulong _remaining;

        public int Current { get; private set; }

        public bool MoveNext()
        {
            while (_remaining == 0)
            {
                if (_next == _words.Length)
                {
                    return false;
                }

                _remaining = _words[_next++];
            }

            Current = ((_next - 1) << 6) + BitOperations.TrailingZeroCount(_remaining);
            _remaining &= _remaining - 1;
            return true;
        }
    }
}
