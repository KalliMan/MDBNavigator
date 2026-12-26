using System.Text;

namespace MDBNavigator.Providers.MongoDb
{
    // Names in messages.
    internal static class MongoWords
    {
        private const int MaxShown = 60;
        // Longer than every name there is, so a longer one is no slip of the pen. Also bounds the work of a comparison.
        private const int MaxCompared = 40;

        // A name of the user's in quotes: one line, not longer than a message can bear, and never half a character.
        internal static string Quoted(string name)
        {
            var shown = new StringBuilder("\"", MaxShown + 3);
            var at = 0;
            while (at < name.Length)
            {
                // Two of them for an emoji. A half without its other half has no character.
                var isCharacter = Rune.TryGetRuneAt(name, at, out var character);
                var length = isCharacter ? character.Utf16SequenceLength : 1;
                if (at + length > MaxShown)
                {
                    shown.Append('…');
                    break;
                }
                shown.Append(isCharacter && !Rune.IsControl(character) ? character.ToString() : "?");
                at += length;
            }
            return shown.Append('"').ToString();
        }

        // " Did you mean find?", or nothing when no known name is close.
        internal static string DidYouMean(string name, IEnumerable<string> known) => Nearest(name, known) is { } near ? $" Did you mean {near}?" : "";

        // The known name with the fewest typing mistakes between it and this one, not counting case: one for a short name, one more for every
        // three letters. The first of several.
        internal static string? Nearest(string name, IEnumerable<string> known)
        {
            if (name.Length > MaxCompared)
            {
                return null;
            }
            string? nearest = null;
            var fewest = Math.Max(1, name.Length / 3) + 1;
            foreach (var candidate in known)
            {
                var mistakes = Mistakes(name.ToLowerInvariant(), candidate.ToLowerInvariant());
                if (mistakes < fewest)
                {
                    (nearest, fewest) = (candidate, mistakes);
                }
            }
            return nearest;
        }

        // Letters to add, leave out, change, or swap with the next one.
        private static int Mistakes(string a, string b)
        {
            var rows = new int[a.Length + 1, b.Length + 1];
            for (var i = 0; i <= a.Length; i++)
            {
                for (var j = 0; j <= b.Length; j++)
                {
                    if (i == 0 || j == 0)
                    {
                        rows[i, j] = i + j;
                        continue;
                    }
                    var change = rows[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1);
                    rows[i, j] = Math.Min(change, Math.Min(rows[i - 1, j], rows[i, j - 1]) + 1);
                    if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    {
                        rows[i, j] = Math.Min(rows[i, j], rows[i - 2, j - 2] + 1);
                    }
                }
            }
            return rows[a.Length, b.Length];
        }
    }
}
