using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Assets
{
    /// <summary> describes variable fields in an observed asset path </summary>
    internal readonly record struct AssetPathField
    {
        [InlineArray(5)]
        private struct FieldPositions
        {
            public int First;
        }

        private readonly FieldPositions _positions;
        public string Path { get; }
        public int Count { get; }
        public int Start => _positions.First;
        public bool IsLetter => char.IsAsciiLetter(Path[Start]);
        public bool IsModelVariant => Count == 1 && Start == Path.Length - 5 && Path.EndsWith(".mdl", StringComparison.Ordinal);

        private bool IsVfxVariantPosition => Count == 1 && Start > 0 && Start == Path.Length - 7
            && Path.EndsWith(".avfx", StringComparison.Ordinal) && char.IsAsciiLetterLower(Path[Start + 1]);

        private bool IsVfxLetterVariant => IsVfxVariantPosition && char.IsAsciiDigit(Path[Start - 1])
            && (char.IsAsciiLetterLower(Path[Start]) || Path[Start] == '_');

        public bool IsVfxNumberVariant => IsVfxVariantPosition && char.IsAsciiLetterLower(Path[Start - 1])
            && (char.IsAsciiDigit(Path[Start]) || Path[Start] == '_')
            && GameAssetPathRules.IsBackgroundPath(Path, StringComparison.Ordinal);

        public bool IsVfxLetterBeforeUnderscore => Count == 1 && Start > 0 && (Start == Path.Length - 8
                || Start == Path.Length - 9 && char.IsAsciiDigit(Path[^6]))
            && char.IsAsciiDigit(Path[Start - 1]) && char.IsAsciiLetterLower(Path[Start])
            && Path[Start + 1] == '_' && char.IsAsciiLetterLower(Path[Start + 2])
            && Path.EndsWith(".avfx", StringComparison.Ordinal) && GameAssetPathRules.IsBackgroundPath(Path, StringComparison.Ordinal);

        public string Alphabet => Count switch
        {
            1 when IsModelVariant => "0123456789abcdefghijklmnopqrstuvwxyz",
            1 when IsVfxNumberVariant => "_0123456789",
            1 when IsVfxLetterVariant => "_abcdefghijklmnopqrstuvwxyz",
            1 when IsLetter => "abcdefghijklmnopqrstuvwxyz",
            _ => string.Empty,
        };

        public bool IsVfxSuffix => Count == 3 && Start == GetVfxSuffixStart(Path);
        public bool IsCompound => Count > 1 && !IsVfxSuffix && char.IsAsciiLetter(Path[_positions[Count - 1]]);
        public int Width => Count - (IsCompound ? 1 : 0);
        public bool IsSparse => _positions[Count - 1] - Start + 1 != Count;
        public int this[int index] => _positions[index];

        public AssetPathField(string path, Range range)
        {
            (int start, int count) = range.GetOffsetAndLength(path.Length);

            if (count is < 1 or > 5)
            {
                throw new ArgumentOutOfRangeException(nameof(range));
            }

            FieldPositions positions = new() { First = start };
            for (int index = 1; index < count; ++index)
            {
                positions[index] = start + index;
            }

            Path = path;
            Count = count;
            _positions = positions;
        }

        public AssetPathField(string path, ReadOnlySpan<int> offsets)
        {
            if (offsets.Length is < 1 or > 5)
            {
                throw new ArgumentOutOfRangeException(nameof(offsets));
            }

            FieldPositions positions = new() { First = offsets[0] };
            for (int index = 1; index < offsets.Length; ++index)
            {
                positions[index] = offsets[index];
            }

            Path = path;
            Count = offsets.Length;
            _positions = positions;
        }

        public bool Equals(AssetPathField other)
        {
            if (Count != other.Count || !string.Equals(Alphabet, other.Alphabet, StringComparison.Ordinal))
            {
                return false;
            }

            int previous = 0;
            for (int index = 0; index < Count; ++index)
            {
                int position = _positions[index];

                if (position != other._positions[index]
                    || (Count > 1 && char.IsAsciiLetter(Path[position]) != char.IsAsciiLetter(other.Path[position]))
                    || !Path.AsSpan(previous, position - previous).SequenceEqual(other.Path.AsSpan(previous, position - previous)))
                {
                    return false;
                }

                previous = position + 1;
            }

            return Path.AsSpan(previous).SequenceEqual(other.Path.AsSpan(previous));
        }

        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(Count);
            hash.Add(Alphabet, StringComparer.Ordinal);
            int previous = 0;
            for (int index = 0; index < Count; ++index)
            {
                int position = _positions[index];
                hash.Add(position);
                hash.Add(Count > 1 && char.IsAsciiLetter(Path[position]));
                hash.AddBytes(MemoryMarshal.AsBytes(Path.AsSpan(previous, position - previous)));
                previous = position + 1;
            }

            hash.AddBytes(MemoryMarshal.AsBytes(Path.AsSpan(previous)));
            return hash.ToHashCode();
        }

        private static int GetVfxSuffixStart(ReadOnlySpan<char> path)
        {
            if (!path.EndsWith(".avfx", StringComparison.Ordinal))
            {
                return -1;
            }

            int start = path.Length - 8;

            if (start > 0 && char.IsAsciiDigit(path[^6]))
            {
                --start;
            }

            return start > 0 && (char.IsAsciiDigit(path[start - 1]) || path[start - 1] == '_')
                && IsVfxSuffixValue(path.Slice(start, 3)) ? start : -1;
        }

        public static bool IsVfxSuffixValue(ReadOnlySpan<char> value)
            => value.Length == 3 && char.IsAsciiLetterLower(value[0]) && char.IsAsciiDigit(value[1]) && char.IsAsciiLetterLower(value[2]);

        public SqpackCrcField.Pattern CreateNumericPattern(SqpackCrcField.Patterns patterns, int offset = 0)
        {
            Span<int> positions = stackalloc int[4];
            for (int index = 0; index < Count; ++index)
            {
                positions[index] = this[index] - offset;
            }

            return patterns.Create(Path.AsSpan(offset), positions[..Count], IsCompound);
        }

        public void WriteValue(Span<char> destination, SqpackCrcField.FieldValue value, int offset = 0)
        {
            int width = Width;
            if (!IsSparse)
            {
                WriteNumber(value.Number, destination.Slice(Start - offset, width));
            }
            else
            {
                Span<char> digits = stackalloc char[5];
                WriteNumber(value.Number, digits[..width]);
                for (int digit = 0; digit < width; ++digit)
                {
                    destination[this[digit] - offset] = digits[digit];
                }
            }

            if (IsCompound)
            {
                destination[this[Width] - offset] = value.Letter;
            }
        }

        public static void WriteNumber(int number, Span<char> digits)
        {
            ReadOnlySpan<char> format = digits.Length switch { 1 => "D1", 2 => "D2", 3 => "D3", 4 => "D4", _ => "D5" };
            number.TryFormat(digits, out _, format, System.Globalization.CultureInfo.InvariantCulture);
        }

        internal enum FieldMode
        {
            /// <summary> single and combined fields, including VFX suffixes </summary>
            All,
            /// <summary> single and combined decimal fields </summary>
            Numbers,
            /// <summary> contiguous decimal fields and terminal letters </summary>
            Simple,
        }

        /// <summary> reuses scratch storage while collecting observed filename fields </summary>
        internal sealed class Collector(FieldMode mode = FieldMode.All)
        {
            private readonly List<Range> _numbers = [];
            private readonly int[] _positions = new int[4];

            /// <summary> merges observed filename fields into the supplied table </summary>
            public void Collect(IEnumerable<string> paths, Dictionary<AssetPathField, (int First, int Last, uint Letters)> ranges,
                CancellationToken cancellationToken = default)
            {
                List<Range> numbers = _numbers;
                int[] positions = _positions;
                foreach (string path in paths)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int filenameStart = path.LastIndexOf('/') + 1;
                    numbers.Clear();
                    ReadOnlySpan<char> filename = path.AsSpan(filenameStart);
                    int filenameEnd = filename.LastIndexOf('.');
                    int offset = 0;
                    while (offset < filenameEnd)
                    {
                        int start = offset++;

                        if (!char.IsAsciiDigit(filename[start]))
                        {
                            if (mode == FieldMode.All && (char.IsAsciiLetterLower(filename[start]) || filename[start] == '_'))
                            {
                                AssetPathField field = new(path, (filenameStart + start)..(filenameStart + 1 + start));

                                if (field.IsVfxLetterVariant || field.IsVfxNumberVariant || field.IsVfxLetterBeforeUnderscore || char.IsAsciiLetterLower(filename[start])
                                    && start + 1 < filenameEnd && char.IsAsciiDigit(filename[start + 1]))
                                {
                                    AddRange(field, filename[start]);
                                }
                            }

                            continue;
                        }

                        int end = start + 1;
                        while (end < filename.Length && char.IsAsciiDigit(filename[end]))
                        {
                            ++end;
                        }

                        // preserve decimal width and avoid enumerating large identifiers
                        if (end - start <= 4)
                        {
                            int value = int.Parse(filename[start..end], System.Globalization.CultureInfo.InvariantCulture);
                            Range range = (filenameStart + start)..(filenameStart + end);
                            AddRange(new(path, range), value);

                            if (mode != FieldMode.Simple)
                            {
                                numbers.Add(range);
                            }
                        }

                        offset = end;
                    }

                    if (mode != FieldMode.Numbers && filenameEnd > 0 && filename[filenameEnd - 1] is >= 'a' and <= 'z')
                    {
                        AddRange(new(path, (filenameStart + filenameEnd - 1)..(filenameStart + filenameEnd)), filename[filenameEnd - 1]);
                    }

                    int suffixStart = mode == FieldMode.All ? GetVfxSuffixStart(path) : -1;

                    if (suffixStart >= 0)
                    {
                        AddRange(new(path, suffixStart..(suffixStart + 3)), 0);
                    }

                    if (mode != FieldMode.Simple)
                    {
                        AddNumericPatterns(0, 0);
                    }

                    void AddNumericPatterns(int first, int count)
                    {
                        for (int number = first; number < numbers.Count; ++number)
                        {
                            (int start, int width) = numbers[number].GetOffsetAndLength(path.Length);

                            if (count + width > positions.Length)
                            {
                                continue;
                            }

                            for (int digit = 0; digit < width; ++digit)
                            {
                                positions[count + digit] = start + digit;
                            }

                            if (count > 0)
                            {
                                AddRange(new(path, positions.AsSpan(0, count + width)), 0);
                            }

                            if (mode == FieldMode.All && count + width <= 2 && filenameEnd > 0 && path[filenameStart + filenameEnd - 1] is >= 'a' and <= 'z')
                            {
                                int value = 0;
                                for (int digit = 0; digit < count + width; ++digit)
                                {
                                    value = value * 10 + path[positions[digit]] - '0';
                                }

                                positions[count + width] = filenameStart + filenameEnd - 1;
                                AddRange(new(path, positions.AsSpan(0, count + width + 1)), value);
                            }

                            if (count + width < positions.Length)
                            {
                                AddNumericPatterns(number + 1, count + width);
                            }
                        }
                    }
                }

                void AddRange(AssetPathField field, int value)
                {
                    uint letters = field.IsCompound ? 1U << (field.Path[field[field.Count - 1]] - 'a') : 0;
                    ranges[field] = ranges.TryGetValue(field, out (int First, int Last, uint Letters) range)
                        ? (Math.Min(value, range.First), Math.Max(value, range.Last), range.Letters | letters)
                        : (value, value, letters);
                }
            }
        }
    }
}
