namespace MDBNavigator.Workbench.Application.TableCopy
{
    // Why the rows of several tables can't be replaced. One text for the check before the question and for the copy itself.
    public static class ReplaceRefusal
    {
        // Why the rows of these tables can't be replaced; null when the keys allow it. Circles come before keys from outside.
        public static string? Of(TableCopyOrder order)
        {
            if (order.Circles.Count > 0)
            {
                var circle = order.Circles[0];
                return $"{string.Join(", ", circle.Take(circle.Count - 1))} and {circle[^1]} refer to each other through foreign keys, so their rows can't be replaced here.";
            }

            if (order.FromOutside.Count == 0)
            {
                return null;
            }

            var first = order.FromOutside
                .OrderBy(key => key.FromSchema, StringComparer.Ordinal)
                .ThenBy(key => key.FromTable, StringComparer.Ordinal)
                .ThenBy(key => key.ToTable, StringComparer.Ordinal)
                .First();
            // Tables, not keys: one table can have several.
            var more = order.FromOutside.Select(key => (key.FromSchema, key.FromTable)).Distinct().Count() - 1;
            var text = $"{first.FromSchema}.{first.FromTable} refers to {first.ToTable} and isn't picked, so the rows of {first.ToTable} can't be replaced. Pick it too, or leave {first.ToTable} out.";
            return more switch
            {
                0 => text,
                1 => text + " 1 more table like this.",
                _ => text + $" {more} more tables like this."
            };
        }
    }
}
