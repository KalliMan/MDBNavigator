using MDBNavigator.Providers.Abstractions.Schema;
using System.Text;
using System.Text.RegularExpressions;

namespace MDBNavigator.Workbench.Application.Assistant
{
    public record SchemaText(string Text, bool Truncated);

    // The names and types of a database's tables, views and columns as plain text for the model's prompt. Never rows,
    // and no function bodies (functions are left out altogether).
    public static class AssistantSchemaText
    {
        // Kept free (the whole lines stop short of it) for the names-only header and the cut line, so they always fit.
        private const int ReservedChars = 120;
        private const string NamesOnlyHeader = "-- more tables and views, names only:";
        private const string CutLine = "-- the list is cut here: the database has more";

        // searchPathLabel: what the first line calls the schemas a name without one is looked up in (AssistantPrompts,
        // SearchPathLabel); PostgreSQL's word unless the caller says otherwise.
        public static SchemaText Build(CompletionSchema schema, string focusText, int maxChars, string searchPathLabel = "search_path")
        {
            var budget = Math.Max(0, maxChars - ReservedChars);
            var lines = new List<string> { searchPathLabel + ": " + string.Join(", ", schema.SearchPath) };
            var used = lines[0].Length + 1;

            var relations = Order(schema, focusText);
            var next = 0;

            // Whole lines (with columns) while they fit.
            for (; next < relations.Count; next++)
            {
                var line = Describe(relations[next]);
                if (used + line.Length + 1 > budget)
                {
                    break;
                }
                lines.Add(line);
                used += line.Length + 1;
            }

            // Then names only, on one line, so a big database still shows what exists.
            if (next < relations.Count)
            {
                var names = new StringBuilder();
                var namesUsed = used + NamesOnlyHeader.Length + 1;
                // The names may use the reserve too, except the room for the cut line that follows.
                var namesLimit = maxChars - (CutLine.Length + 1);
                for (; next < relations.Count; next++)
                {
                    var name = relations[next].Schema + "." + relations[next].Name;
                    var added = (names.Length == 0 ? 0 : 2) + name.Length;
                    if (namesUsed + names.Length + added + 1 > namesLimit)
                    {
                        break;
                    }
                    if (names.Length > 0)
                    {
                        names.Append(", ");
                    }
                    names.Append(name);
                }

                // A header with no names under it would only be noise.
                if (names.Length > 0)
                {
                    lines.Add(NamesOnlyHeader);
                    lines.Add(names.ToString());
                }
            }

            var truncated = next < relations.Count || schema.Truncated;
            if (truncated)
            {
                lines.Add(CutLine);
            }

            return new SchemaText(string.Join("\n", lines), truncated);
        }

        // TrimEnd: a SQLite column can have no type.
        private static string Describe(CompletionRelation relation)
        {
            var name = $"{relation.Kind} {relation.Schema}.{relation.Name}";
            if (relation.ColumnsUnknown)
            {
                return name + " (columns not known)";
            }
            var columns = relation.Columns.Where(c => !c.NotForAssistant).Select(c => $"{c.Name} {c.DataType}".TrimEnd()).ToList();
            var more = columns.Count == relation.Columns.Count ? "" : columns.Count == 0 ? "columns without a plain name" : "; more columns without a plain name";
            return $"{name}({string.Join(", ", columns)}{more})";
        }

        // Relations named in the user's text first, then those the search path reaches, then the rest. Within a group by
        // schema (in search-path order for the second group), then name.
        private static List<CompletionRelation> Order(CompletionSchema schema, string focusText)
        {
            var searchPath = schema.SearchPath.ToList();

            int Group(CompletionRelation relation)
            {
                if (IsNamedIn(focusText, relation.Name))
                {
                    return 0;
                }
                return searchPath.Contains(relation.Schema) ? 1 : 2;
            }

            int SchemaRank(CompletionRelation relation, int group)
                => group == 1 ? searchPath.IndexOf(relation.Schema) : 0;

            return schema.Relations
                .Select(relation => (Relation: relation, Group: Group(relation)))
                .OrderBy(x => x.Group)
                .ThenBy(x => SchemaRank(x.Relation, x.Group))
                .ThenBy(x => x.Relation.Schema, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Relation.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Relation)
                .ToList();
        }

        // Whole word, any case: "film" is named in "select * from Film", but not in "films of 2006".
        private static bool IsNamedIn(string focusText, string name)
            => !string.IsNullOrEmpty(focusText) && !string.IsNullOrEmpty(name)
                && Regex.IsMatch(focusText, @"\b" + Regex.Escape(name) + @"\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    TimeSpan.FromSeconds(1));
    }
}
