using System.Globalization;

namespace MDBNavigator.Providers.MySql
{
    // Which of the two servers this is, and its version, from the text it sends when a connection opens ("8.4.13",
    // "11.8.10-MariaDB-ubu2404"). Everything that differs between MySQL and MariaDB asks here; nothing else compares
    // versions (spec, decision 7).
    internal sealed record MySqlServerInfo(bool IsMariaDb, Version Version)
    {
        // MariaDB 10 and older put this in front of their real version, so that old MySQL replicas accept them.
        private const string ReplicationPrefix = "5.5.5-";

        // "MySQL 8.4", "MariaDB 11.8": which of the two, and the version as far as it changes the SQL. Only the parsed numbers, never
        // the server's own text, which a server can fill with anything. Without a number in the text, the name alone.
        internal string ProductName
        {
            get
            {
                return Version.Major == 0 ? Name : $"{Name} {Version.Major}.{Version.Minor}";
            }
        }

        // Without the version.
        internal string Name => IsMariaDb ? "MariaDB" : "MySQL";

        // Whether EXPLAIN writes the JSON the plan viewer reads: MySQL from 8.3 on (explain_json_format_version 2), MariaDB its own
        // in every supported version. A version that couldn't be read (0) is let through, and the server answers for itself.
        internal bool HasPlanFormat => IsMariaDb || Version.Major == 0 || Version >= new Version(8, 3);

        // The type vector: MySQL 9.0 and MariaDB 11.7. As HasPlanFormat, a version that couldn't be read is let through.
        internal bool HasVectors => Version.Major == 0 || Version >= (IsMariaDb ? new Version(11, 7) : new Version(9, 0));

        // MariaDB's JSON functions take any number of levels from 12.2 on (MDEV-32854), 31 before. MySQL takes 100.
        internal bool TakesDeepJson => IsMariaDb && Version >= new Version(12, 2);

        // The first statement of every session of a table copy or an import. A global setting must not cut a SELECT short (rows and columns would
        // be missing from a copy that says it is complete), leave the names in SHOW CREATE TABLE without quotes, or end a statement
        // that runs long: a copy has no time limit.
        internal string AllRowsSql => "SET SESSION sql_select_limit = 18446744073709551615, sql_quote_show_create = 1, "
            + (IsMariaDb ? "max_statement_time = 0" : "max_execution_time = 0");

        // The plan column's type, which tells the UI how to read it (IQueryRunner.StreamPlan).
        internal string PlanFormat => IsMariaDb ? "mariadb-json" : "mysql-json";

        internal static MySqlServerInfo Parse(string text)
        {
            var isMariaDb = text.Contains("MariaDB", StringComparison.OrdinalIgnoreCase);
            if (isMariaDb && text.StartsWith(ReplicationPrefix, StringComparison.Ordinal))
            {
                text = text[ReplicationPrefix.Length..];
            }

            // Up to three leading numbers; hosts add their own text after them ("8.0.39-0ubuntu0.22.04.1",
            // "8.0.mysql_aurora.3.05.2"). What isn't there is 0.
            var numbers = new int[3];
            var parts = text.Split('.', 4);
            for (var i = 0; i < Math.Min(3, parts.Length); i++)
            {
                var digits = parts[i].TakeWhile(char.IsAsciiDigit).Count();
                if (!int.TryParse(parts[i].AsSpan(0, digits), NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i])
                    || digits < parts[i].Length)
                {
                    break;
                }
            }
            return new MySqlServerInfo(isMariaDb, new Version(numbers[0], numbers[1], numbers[2]));
        }
    }
}
