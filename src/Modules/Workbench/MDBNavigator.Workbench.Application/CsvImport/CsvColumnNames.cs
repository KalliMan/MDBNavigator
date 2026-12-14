using System.Text;

namespace MDBNavigator.Workbench.Application.CsvImport
{
    // Suggests names for the new table and its columns. Names are always quoted in SQL, so this only sets a tidy style
    // (lower case, letters, digits and underscores); the user can type any name.
    public static class CsvColumnNames
    {
        // PostgreSQL's limit, in UTF-8 bytes.
        private const int MaxBytes = 63;

        // null or empty headers become column_{i+1}; a name already taken gets _2, _3, ...
        public static IReadOnlyList<string> Suggest(IReadOnlyList<string?> headers)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            var names = new List<string>(headers.Count);
            for (var i = 0; i < headers.Count; i++)
            {
                var name = Normalize(headers[i]);
                if (name.Length == 0)
                {
                    name = $"column_{i + 1}";
                }
                else if (char.IsDigit(name[0]))
                {
                    name = "column_" + name;
                }

                names.Add(Unique(CutToBytes(name, MaxBytes), used));
            }
            return names;
        }

        // From the file name, without its extension: table_ in front when it starts with a digit, imported_data when empty.
        public static string SuggestTable(string? fileName)
        {
            var name = Normalize(string.IsNullOrEmpty(fileName) ? null : Path.GetFileNameWithoutExtension(fileName));
            if (name.Length == 0)
            {
                return "imported_data";
            }
            return CutToBytes(char.IsDigit(name[0]) ? "table_" + name : name, MaxBytes);
        }

        // Trimmed and lower case; every character that isn't a letter or digit becomes _, runs of _ collapse into one, and
        // _ is trimmed from both ends.
        private static string Normalize(string? text)
        {
            if (text is null)
            {
                return string.Empty;
            }

            var lower = text.Trim().ToLowerInvariant();
            var result = new StringBuilder(lower.Length);
            foreach (var rune in lower.EnumerateRunes())
            {
                if (Rune.IsLetterOrDigit(rune))
                {
                    result.Append(rune.ToString());
                }
                else if (result.Length > 0 && result[^1] != '_')
                {
                    result.Append('_');
                }
            }
            return result.ToString().Trim('_');
        }

        // Cut after a whole character, so the UTF-8 form is at most maxBytes.
        private static string CutToBytes(string name, int maxBytes)
        {
            if (Encoding.UTF8.GetByteCount(name) <= maxBytes)
            {
                return name;
            }

            var result = new StringBuilder();
            var bytes = 0;
            foreach (var rune in name.EnumerateRunes())
            {
                bytes += rune.Utf8SequenceLength;
                if (bytes > maxBytes)
                {
                    break;
                }
                result.Append(rune.ToString());
            }
            return result.ToString().TrimEnd('_');
        }

        private static string Unique(string name, HashSet<string> used)
        {
            var candidate = name;
            for (var n = 2; !used.Add(candidate); n++)
            {
                var suffix = "_" + n;
                candidate = CutToBytes(name, MaxBytes - suffix.Length) + suffix;
            }
            return candidate;
        }
    }
}
