using Intoner.Objects.Assets;
using Intoner.Objects.Utils;

namespace Intoner.Objects.Catalog
{
    /// <summary> parses catalog text, quoted phrases and exact resource paths </summary>
    internal readonly record struct ObjectCatalogSearchQuery(string ExactPath, ObjectCatalogSearchQuery.Token[] Tokens)
    {
        internal string? ExactName { get; init; }
        internal string? PathFragment { get; init; }
        internal string? FileName { get; init; }
        private string? DirectoryIdentifier { get; init; }

        internal bool IdentifiesDirectoryOf(string path)
            => DirectoryIdentifier is not null && ObjectCatalogSearchFields.ContainsDirectory(path, DirectoryIdentifier);

        internal bool IsFileNameOf(string path)
            => FileName is not null && Path.GetFileName(path.AsSpan()).Equals(FileName, StringComparison.OrdinalIgnoreCase);

        internal static bool IsPath(string text)
            => text.Contains('/') && !ContainsWhiteSpace(text);

        private static bool ContainsWhiteSpace(string text)
        {
            foreach (char character in text.AsSpan())
            {
                if (char.IsWhiteSpace(character))
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool IsPlacementFileName(ReadOnlySpan<char> path)
            => GameAssetPathRules.ClassifyNormalizedFilePath(path) is GameAssetFileKind.Mdl or GameAssetFileKind.Sgb or GameAssetFileKind.Avfx;

        internal bool MatchesRemainingTokens(string field)
        {
            for (int i = 1; i < Tokens.Length; ++i)
            {
                if (!Tokens[i].Matches(field))
                {
                    return false;
                }
            }

            return true;
        }

        public ObjectCatalogSearchRank GetNameRank(ReadOnlySpan<char> normalizedName, ulong characters = ulong.MaxValue)
        {
            if (normalizedName.Length != 0 && normalizedName.Equals(ExactName, StringComparison.Ordinal))
            {
                return ObjectCatalogSearchRank.ExactName;
            }

            int matches = 0;
            int words = 0;
            foreach (Token token in Tokens)
            {
                if ((characters & token.Characters) != token.Characters)
                {
                    continue;
                }

                TokenMatch match = token.Find(normalizedName, preferWholeWord: true);
                words += match == TokenMatch.WholeWord ? 1 : 0;
                matches += match != TokenMatch.None ? 1 : 0;
            }

            if (words == Tokens.Length)
            {
                return ObjectCatalogSearchRank.WholeName;
            }

            if (matches == Tokens.Length)
            {
                return ObjectCatalogSearchRank.Name;
            }

            return matches != 0 ? ObjectCatalogSearchRank.PartialName : ObjectCatalogSearchRank.Context;
        }

        internal enum TokenMatch : byte
        {
            None,
            Partial,
            WholeWord,
        }

        internal readonly record struct Token(string Text, bool Quoted)
        {
            public ulong Characters { get; } = SearchTermUtility.GetCharacterMask(Text);
            private bool IsHousingFragment { get; } = Text.Length < 7 && ("indoor".Contains(Text, StringComparison.Ordinal) || "outdoor".Contains(Text, StringComparison.Ordinal));
            private bool IsNumber { get; } = SearchTermUtility.IsAsciiNumber(Text);

            internal bool MatchesByCharacter => Text.Length == 1 && char.IsAsciiLetterLower(Text[0]) && !Quoted && !IsHousingFragment;

            public bool MatchesAny(string[] fields)
            {
                for (int i = 0; i < fields.Length; ++i)
                {
                    if (Matches(fields[i]))
                    {
                        return true;
                    }
                }

                return false;
            }

            public bool Matches(ReadOnlySpan<char> field)
                => Find(field, preferWholeWord: false) != TokenMatch.None;

            internal TokenMatch Find(ReadOnlySpan<char> field, bool preferWholeWord)
            {
                TokenMatch found = TokenMatch.None;
                int offset = 0;
                while (offset < field.Length)
                {
                    int position = Text.Length == 1 ? field[offset..].IndexOf(Text[0])
                        : field[offset..].IndexOf(Text, StringComparison.Ordinal);
                    if (position < 0)
                    {
                        break;
                    }

                    int start = offset + position;
                    int end = start + Text.Length;
                    bool left = start == 0 || field[start - 1] == ' ' || field[start - 1] == '\n';
                    bool right = end == field.Length || field[end] == ' ' || field[end] == '\n';
                    if (left && right)
                    {
                        return TokenMatch.WholeWord;
                    }

                    if (!Quoted
                        && !(IsNumber && (start > 0 && char.IsAsciiDigit(field[start - 1])
                            || end < field.Length && char.IsAsciiDigit(field[end])))
                        && (left || !IsHousingFragment || !InsideHousingArea(field, start, end)))
                    {
                        if (!preferWholeWord)
                        {
                            return TokenMatch.Partial;
                        }

                        found = TokenMatch.Partial;
                    }

                    offset = start + 1;
                }

                return found == TokenMatch.None && !Quoted && !IsNumber && Text.Length > 1 && MatchesJoinedWords(field)
                    ? TokenMatch.Partial : found;
            }

            private bool MatchesJoinedWords(ReadOnlySpan<char> field)
            {
                ReadOnlySpan<char> token = Text;
                int offset = 0;
                while (offset < field.Length)
                {
                    int position = field[offset..].IndexOf(token[0]);
                    if (position < 0)
                    {
                        break;
                    }

                    int start = offset + position;
                    offset = start + 1;
                    if (start > 0 && field[start - 1] != ' ')
                    {
                        continue;
                    }

                    ReadOnlySpan<char> suffix = field[start..];
                    int firstSpace = suffix.IndexOf(' ');
                    if (firstSpace < 0)
                    {
                        break;
                    }

                    if (firstSpace >= token.Length || !token.StartsWith(suffix[..firstSpace], StringComparison.Ordinal))
                    {
                        continue;
                    }

                    ReadOnlySpan<char> remaining = token[firstSpace..];
                    ReadOnlySpan<char> tail = suffix[(firstSpace + 1)..];
                    foreach (Range range in tail.Split(' '))
                    {
                        ReadOnlySpan<char> word = tail[range];
                        if (!remaining.StartsWith(word, StringComparison.Ordinal))
                        {
                            break;
                        }

                        remaining = remaining[word.Length..];
                        if (remaining.IsEmpty)
                        {
                            return true;
                        }
                    }
                }

                return false;
            }

            private static bool InsideHousingArea(ReadOnlySpan<char> field, int start, int end)
            {
                int left = start;
                int right = end;
                while (left > 0 && char.IsLetter(field[left - 1]))
                {
                    --left;
                }

                while (right < field.Length && char.IsLetter(field[right]))
                {
                    ++right;
                }

                return field[left..right] is "indoor" or "outdoor";
            }
        }

        public static ObjectCatalogSearchQuery Parse(string text)
        {
            string path = text.Length >= 2 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : text;
            string normalizedPath = GameAssetPathRules.NormalizeGamePath(path);

            if (IsPath(normalizedPath))
            {
                return Path.HasExtension(normalizedPath) ? new(normalizedPath, [])
                    : new(string.Empty, []) { PathFragment = normalizedPath };
            }

            Token[] tokens = SearchTermUtility.BuildSearchTokens(text, allowQuotedPhrases: true, static (value, quoted) =>
                new Token(SearchTermUtility.NormalizeWords(value), quoted));
            return new(string.Empty, tokens)
            {
                ExactName = SearchTermUtility.NormalizeWords(text),
                DirectoryIdentifier = path.Contains('_') && !ContainsWhiteSpace(path) ? path : null,
                FileName = IsPlacementFileName(path) ? path : null,
            };
        }
    }
}