using MDBNavigator.Providers.Abstractions.Schema;
using System.Text.RegularExpressions;

namespace MDBNavigator.Workbench.Application.Assistant
{
    // The indexes of the tables in a query's plan, as plain text for the model's prompt: without them it suggests ones that are there already.
    public static partial class AssistantIndexText
    {
        public const int MaxChars = 4_000;

        // For each name, key and condition.
        private const int MaxPartChars = 200;
        private const string CutLine = "-- the list is cut here: other tables may have indexes";
        private const string Descending = " DESC";

        [GeneratedRegex(@"\s+")]
        private static partial Regex WhiteSpace();

        // One line for each table among the relations, in their order; views only when they have an index.
        // names: how the database compares names.
        public static string Build(IReadOnlyList<IndexKey> keys, IReadOnlyList<CompletionRelation> relations, StringComparison names)
        {
            // The cut line always fits.
            var budget = MaxChars - CutLine.Length;
            var lines = new List<string>();
            var used = 0;
            foreach (var relation in relations)
            {
                var own = keys.Where(key => string.Equals(key.Schema, relation.Schema, names) && string.Equals(key.Table, relation.Name, names)).ToList();
                // SQLite: what has no known columns wasn't asked for its indexes either, so "no indexes" could be wrong.
                if (own.Count == 0 && (relation.Kind == "view" || relation.ColumnsUnknown))
                {
                    continue;
                }
                var line = Describe(relation, own, names);
                if (used + line.Length + 1 > budget)
                {
                    lines.Add(CutLine);
                    break;
                }
                lines.Add(line);
                used += line.Length + 1;
            }
            return string.Join("\n", lines);
        }

        private static string Describe(CompletionRelation relation, List<IndexKey> keys, StringComparison names)
        {
            var name = $"{Part(relation.Schema)}.{Part(relation.Name)}: ";
            if (keys.Count == 0)
            {
                return name + "no indexes";
            }
            // A column's name can hold a value (SQLite), and then it stays here, with the whole index.
            var hidden = relation.Columns.Where(column => column.NotForAssistant).Select(column => column.Name).ToList();
            var indexes = keys.GroupBy(key => key.Name, StringComparer.Ordinal).ToList();
            var shown = indexes.Where(index => !index.Any(key => IsHidden(key.Key, hidden, names))).Select(index => Describe(index.ToList())).ToList();
            if (shown.Count < indexes.Count)
            {
                shown.Add("more indexes");
            }
            return name + string.Join("; ", shown);
        }

        private static bool IsHidden(string? key, List<string> hidden, StringComparison names)
        {
            if (key is null)
            {
                return false;
            }
            var column = key.EndsWith(Descending, StringComparison.Ordinal) ? key[..^Descending.Length] : key;
            return hidden.Any(name => string.Equals(name, column, names) || string.Equals(name, key, names));
        }

        // "index idx_len (len DESC, title) include (lang_id) where title <> 'x'::text"
        private static string Describe(List<IndexKey> index)
        {
            var first = index[0];
            var included = index.Where(key => key.IsIncluded).ToList();
            return $"{first.Kind} {Part(first.Name)}"
                + (first.Method is { } method ? $" using {Part(method)}" : "")
                + $" ({Keys(index.Where(key => !key.IsIncluded))})"
                + (included.Count > 0 ? $" include ({Keys(included)})" : "")
                + first.Condition switch
                {
                    null => "",
                    "" => " for some of the rows",
                    var condition => $" where {Part(condition)}"
                };
        }

        private static string Keys(IEnumerable<IndexKey> keys) => string.Join(", ", keys.Select(key => key.Key is { } text ? Part(text) : "(expression)"));

        // Short, and on one line: a SQLite file is somebody else's, and a name with line breaks could look like a part of the prompt.
        private static string Part(string text)
        {
            var line = WhiteSpace().Replace(text, " ");
            return line.Length > MaxPartChars ? line[..MaxPartChars] : line;
        }
    }
}
