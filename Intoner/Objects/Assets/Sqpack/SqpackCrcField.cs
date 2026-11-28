using Lumina.Misc;
using System.Collections.Concurrent;
using System.Numerics;
using System.Text;

namespace Intoner.Objects.Assets;

/// <summary> recovers fixed filename fields from a SqPack's CRC </summary>
internal readonly struct SqpackCrcField
{
    private static readonly uint[] Forward = BuildForwardTable();
    private static readonly byte[] Reverse = BuildReverseTable();
    private static readonly ConcurrentDictionary<int, uint[]> InverseShifts = new();

    private readonly uint[] _inverse;
    private readonly uint _contribution;
    private readonly int _width;

    public SqpackCrcField(ReadOnlySpan<char> pattern, int start, int width)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, 4);
        ArgumentOutOfRangeException.ThrowIfNegative(start);

        if (start > pattern.Length - width)
        {
            throw new ArgumentOutOfRangeException(nameof(start));
        }

        ReadOnlySpan<char> suffix = pattern[(start + width)..];
        _inverse = InverseShifts.GetOrAdd(Encoding.UTF8.GetByteCount(suffix) + sizeof(uint), BuildInverseShift);
        Span<byte> zeros = stackalloc byte[sizeof(uint)];
        zeros.Clear();
        uint prefix = Crc32.Get(pattern[..start]);
        uint field = Crc32.Get(zeros[..width], ~prefix);
        // reversing four zero bytes recovers the little endian input word
        _contribution = Apply(_inverse, Crc32.Get(suffix, uint.MaxValue)) ^ ReverseZeros(field, sizeof(uint));
        _width = width;
    }

    /// <summary> fixed-byte key for joining field patterns to hashes </summary>
    public uint HashKey => _contribution & PaddingMask;

    private uint PaddingMask => (1U << ((sizeof(uint) - _width) * 8)) - 1;

    public uint GetHashKey(uint filenameHash)
        => Apply(_inverse, filenameHash) & PaddingMask;

    public bool TryReadBytes(uint filenameHash, out uint bytes)
    {
        bytes = Apply(_inverse, filenameHash) ^ _contribution;

        if ((bytes & PaddingMask) != 0)
        {
            bytes = 0;
            return false;
        }

        bytes >>= (sizeof(uint) - _width) * 8;
        return true;
    }

    public bool TryWriteCharacters(uint hash, Span<char> destination)
    {
        if (!TryReadBytes(hash, out uint bytes))
        {
            return false;
        }

        for (int i = 0; i < _width; ++i)
        {
            destination[i] = (char)(byte)bytes;
            bytes >>= 8;
        }

        return true;
    }

    public bool TryReadNumber(uint filenameHash, out int value)
    {
        value = 0;

        if (!TryReadBytes(filenameHash, out uint bytes))
        {
            return false;
        }

        for (int index = 0; index < _width; ++index)
        {
            int digit = (byte)bytes - '0';

            if ((uint)digit > 9)
            {
                value = 0;
                return false;
            }

            value = value * 10 + digit;
            bytes >>= 8;
        }

        return true;
    }

    private static uint Apply(uint[] table, uint value)
        => table[(byte)value] ^ table[256 + (byte)(value >> 8)]
            ^ table[512 + (byte)(value >> 16)] ^ table[768 + (byte)(value >> 24)];

    private static uint[] BuildForwardTable()
    {
        uint[] table = new uint[256];
        Span<byte> value = stackalloc byte[1];
        for (int index = 0; index < table.Length; ++index)
        {
            value[0] = (byte)index;
            table[index] = Crc32.Get(value, uint.MaxValue);
        }

        return table;
    }

    private static byte[] BuildReverseTable()
    {
        byte[] table = new byte[256];
        for (int index = 0; index < Forward.Length; ++index)
        {
            table[Forward[index] >> 24] = (byte)index;
        }

        return table;
    }

    private static uint ReverseZeros(uint value, int count)
    {
        for (int index = 0; index < count; ++index)
        {
            byte last = Reverse[value >> 24];
            value = ((value ^ Forward[last]) << 8) | last;
        }

        return value;
    }

    private static uint[] BuildInverseShift(int bytes)
    {
        uint[] table = new uint[4 * 256];
        Span<uint> basis = stackalloc uint[8];
        for (int part = 0; part < sizeof(uint); ++part)
        {
            for (int bit = 0; bit < basis.Length; ++bit)
            {
                basis[bit] = ReverseZeros(1U << (part * 8 + bit), bytes);
            }

            int offset = part * 256;
            for (int value = 1; value < 256; ++value)
            {
                int low = value & -value;
                table[offset + value] = table[offset + (value ^ low)] ^ basis[BitOperations.TrailingZeroCount((uint)low)];
            }
        }

        return table;
    }

    /// <summary> reuses numeric layouts within one discovery </summary>
    internal sealed class Patterns
    {
        private readonly Dictionary<(int, int, int, int, bool), Decoder> _layouts = [];

        public int Count => _layouts.Count;

        /// <summary> positions are sorted offsets of up to four digits, or up to two digits and a final letter </summary>
        public Pattern Create(ReadOnlySpan<char> pattern, ReadOnlySpan<int> positions, bool terminalLetter = false)
        {
            if (positions.Length is < 1 or > 4 || (terminalLetter && positions.Length is < 2 or > 3))
            {
                throw new ArgumentOutOfRangeException(nameof(positions));
            }

            Span<int> trailing = stackalloc int[4];
            trailing.Clear();
            uint digits = 0;
            int end = pattern.Length;
            int trailingBytes = 1;
            for (int index = positions.Length - 1; index >= 0; --index)
            {
                int position = positions[index];
                bool letter = terminalLetter && index == positions.Length - 1;

                if (position < 0 || position >= end
                    || (letter ? pattern[position] is < 'a' or > 'z' : !char.IsAsciiDigit(pattern[position])))
                {
                    throw new ArgumentOutOfRangeException(nameof(positions));
                }

                trailingBytes += Encoding.UTF8.GetByteCount(pattern[(position + 1)..end]);
                trailing[index] = trailingBytes++;
                digits |= (uint)(pattern[position] - (letter ? 0x60 : '0')) << (index * 4);
                end = position;
            }

            (int, int, int, int, bool) key = (trailing[0], trailing[1], trailing[2], trailing[3], terminalLetter);

            if (!_layouts.TryGetValue(key, out Decoder? decoder))
            {
                decoder = new(trailing[..positions.Length], terminalLetter);
                _layouts.Add(key, decoder);
            }

            return new(decoder, Crc32.Get(pattern) ^ decoder.Contribution(digits));
        }
    }

    internal readonly record struct FieldValue(int Number, char Letter = '\0');

    internal readonly struct Pattern(Decoder decoder, uint contribution)
    {
        public Decoder Layout => decoder;
        public uint Contribution => contribution;

        /// <summary> writes up to two field values, two indicate an ambiguous spelling </summary>
        public int ReadValues(uint filenameHash, Span<FieldValue> values)
        {
            if (values.Length < 2)
            {
                throw new ArgumentOutOfRangeException(nameof(values));
            }

            return decoder.ReadValues(filenameHash ^ contribution, values);
        }
    }

    /// <summary> joins numeric patterns by their fixed hash contribution </summary>
    internal sealed class PatternIndex<T>
    {
        private sealed class LayoutGroup(Decoder layout)
        {
            public Decoder Layout { get; } = layout;
            public Dictionary<uint, int>? Hashes;
            public int First;
            public uint FirstKey;
            public int Count;
        }

        private readonly Dictionary<Decoder, LayoutGroup> _layouts = [];
        private readonly List<LayoutGroup> _active = [];
        private readonly List<(T Source, uint Digits, int Next)> _patterns = [];

        public void Clear()
        {
            foreach (LayoutGroup group in _active)
            {
                group.Hashes?.Clear();
                group.Count = 0;
            }

            _active.Clear();
            _patterns.Clear();
        }

        public void Add(Pattern pattern, T source)
        {
            if (!_layouts.TryGetValue(pattern.Layout, out LayoutGroup? group))
            {
                group = new(pattern.Layout);
                _layouts.Add(pattern.Layout, group);
            }

            ulong decoded = group.Layout.Decode(pattern.Contribution);
            uint key = (uint)(decoded >> 32);
            int next = -1;

            if (group.Count == 0)
            {
                group.First = _patterns.Count;
                group.FirstKey = key;
                _active.Add(group);
            }
            else
            {
                group.Hashes ??= [];

                if (group.Count == 1)
                {
                    group.Hashes.Add(group.FirstKey, group.First);
                }

                next = group.Hashes.GetValueOrDefault(key, -1);
                group.Hashes[key] = _patterns.Count;
            }

            group.Count++;
            _patterns.Add((source, (uint)decoded, next));
        }

        public void FindMatches(uint hash, List<(T Source, FieldValue Value)> matches)
        {
            matches.Clear();
            Span<FieldValue> values = stackalloc FieldValue[2];
            foreach (LayoutGroup group in _active)
            {
                int entry = group.First;

                ulong decoded = group.Layout.Decode(hash);
                uint key = (uint)(decoded >> 32);

                if (group.Count == 1 ? key != group.FirstKey : !group.Hashes!.TryGetValue(key, out entry))
                {
                    continue;
                }

                while (entry >= 0)
                {
                    (T source, uint digits, int next) = _patterns[entry];
                    int count = group.Layout.ReadDigits((uint)decoded ^ digits, values);
                    for (int index = 0; index < count; ++index)
                    {
                        matches.Add((source, values[index]));
                    }

                    entry = next;
                }
            }
        }
    }

    internal sealed class Decoder
    {
        private readonly ulong[] _inverse = new ulong[8 * 16];
        private readonly uint[] _forward;
        private readonly uint[] _kernels;
        private readonly int _width;
        private readonly bool _terminalLetter;

        public Decoder(ReadOnlySpan<int> trailing, bool terminalLetter = false)
        {
            _width = trailing.Length - (terminalLetter ? 1 : 0);
            _terminalLetter = terminalLetter;
            _forward = new uint[16 * _width + (terminalLetter ? 32 : 0)];
            Span<uint> columns = stackalloc uint[16];
            Span<uint> basis = stackalloc uint[32];
            Span<uint> values = stackalloc uint[32];
            basis.Clear();
            values.Clear();
            List<uint>? kernels = null;
            for (int digit = 0; digit < trailing.Length; ++digit)
            {
                int bits = digit == _width ? 5 : 4;
                for (int bit = 0; bit < bits; ++bit)
                {
                    uint column = Forward[1 << bit];
                    for (int remaining = trailing[digit] - 1; remaining > 0; --remaining)
                    {
                        column = (column >> 8) ^ Forward[(byte)column];
                    }

                    int index = digit * 4 + bit;
                    columns[index] = column;
                    uint value = 1U << index;
                    while (column != 0)
                    {
                        int pivot = BitOperations.Log2(column);

                        if (basis[pivot] == 0)
                        {
                            basis[pivot] = column;
                            values[pivot] = value;
                            break;
                        }

                        column ^= basis[pivot];
                        value ^= values[pivot];
                    }

                    if (column == 0)
                    {
                        (kernels ??= []).Add(value);
                    }
                }

                int offset = digit * 16;
                for (int value = 1; value < 1 << bits; ++value)
                {
                    int low = value & -value;
                    _forward[offset + value] = _forward[offset + (value ^ low)]
                        ^ columns[digit * 4 + BitOperations.TrailingZeroCount((uint)low)];
                }
            }

            _kernels = kernels?.ToArray() ?? [];
            Span<ulong> transformed = stackalloc ulong[4];
            for (int part = 0; part < 8; ++part)
            {
                for (int bit = 0; bit < 4; ++bit)
                {
                    transformed[bit] = Reduce(1U << (part * 4 + bit), basis, values);
                }

                int offset = part * 16;
                for (int value = 1; value < 16; ++value)
                {
                    int low = value & -value;
                    _inverse[offset + value] = _inverse[offset + (value ^ low)]
                        ^ transformed[BitOperations.TrailingZeroCount((uint)low)];
                }
            }
        }

        public uint Contribution(uint digits)
        {
            uint result = 0;
            for (int index = 0; index < _width; ++index)
            {
                result ^= _forward[index * 16 + (int)(digits & 15)];
                digits >>= 4;
            }

            if (_terminalLetter)
            {
                result ^= _forward[_width * 16 + (int)(digits & 31)];
            }

            return result;
        }

        public ulong Decode(uint hash)
        {
            ulong decoded = 0;
            for (int part = 0; part < 8; ++part)
            {
                decoded ^= _inverse[part * 16 + (int)(hash & 15)];
                hash >>= 4;
            }

            return decoded;
        }

        public int ReadValues(uint delta, Span<FieldValue> values)
        {
            ulong decoded = Decode(delta);

            if ((decoded >> 32) != 0)
            {
                return 0;
            }

            return ReadDigits((uint)decoded, values);
        }

        public int ReadDigits(uint digits, Span<FieldValue> values)
        {
            int count = 0;
            int combinations = 1 << _kernels.Length;
            for (int index = 0; index < combinations; ++index)
            {
                if (index > 0)
                {
                    digits ^= _kernels[BitOperations.TrailingZeroCount((uint)index)];
                }

                int value = 0;
                uint remaining = digits;
                bool valid = true;
                for (int digit = 0; digit < _width; ++digit)
                {
                    uint next = remaining & 15;

                    if (next > 9)
                    {
                        valid = false;
                        break;
                    }

                    value = value * 10 + (int)next;
                    remaining >>= 4;
                }

                char letter = '\0';

                if (valid && _terminalLetter)
                {
                    uint next = remaining & 31;
                    valid = next is >= 1 and <= 26;
                    letter = (char)(0x60 + next);
                }

                if (valid)
                {
                    values[count++] = new(value, letter);

                    if (count == 2)
                    {
                        break;
                    }
                }
            }

            return count;
        }

        private static ulong Reduce(uint delta, ReadOnlySpan<uint> basis, ReadOnlySpan<uint> values)
        {
            uint result = 0;
            for (int pivot = 31; pivot >= 0; --pivot)
            {
                if ((delta & (1U << pivot)) != 0 && basis[pivot] != 0)
                {
                    delta ^= basis[pivot];
                    result ^= values[pivot];
                }
            }

            return ((ulong)delta << 32) | result;
        }
    }
}
