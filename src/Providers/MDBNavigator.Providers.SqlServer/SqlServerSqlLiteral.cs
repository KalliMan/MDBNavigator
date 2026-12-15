using System.Globalization;

namespace MDBNavigator.Providers.SqlServer
{
    // Writes a value into T-SQL text. Used only for the review script of table edits; Apply sends values as parameters.
    internal static class SqlServerSqlLiteral
    {
        // N'...' with the quotes doubled, on one line: a script changes line breaks on its way through the editor and the
        // clipboard, and SQL Server drops a backslash together with the line break after it. So a line break or another
        // control character (but the tab) is written as a visible sign, which REPLACE turns back:
        // REPLACE(REPLACE(N'one␍␊two' COLLATE Latin1_General_BIN2, N'␍', NCHAR(13)), N'␊', NCHAR(10)).
        // Joining pieces with + would be plainer, but SQL Server gives up at about 3,000 of them ("Server stack limit"), a
        // text of 1,000 lines. BIN2 so that a sign matches only itself. The length doesn't change, so a text that fits
        // N'...' is never cut.
        internal static string For(string value)
        {
            var controls = value.Where(IsControl).Distinct().ToList();
            var text = value;
            var taken = new HashSet<char>(value);
            var signs = new List<(char Sign, char Control)>();
            foreach (var control in controls)
            {
                var sign = SignsFor(control).First(taken.Add);
                text = text.Replace(control, sign);
                signs.Add((sign, control));
            }
            var literal = $"N'{text.Replace("'", "''")}'";
            return signs.Count == 0 ? literal
                : signs.Aggregate(literal + " COLLATE Latin1_General_BIN2", (inner, sign) =>
                    string.Create(CultureInfo.InvariantCulture, $"REPLACE({inner}, N'{sign.Sign}', NCHAR({(int)sign.Control}))"));
        }

        private static bool IsControl(char c) => (char.IsControl(c) && c != '\t') || c is (char)0x2028 or (char)0x2029;

        // Unicode has a picture for each of the first 32 (U+240A for the line feed). For the others, and when the value has
        // that picture itself: any private or Chinese character it doesn't have.
        private static IEnumerable<char> SignsFor(char control)
            => Enumerable.Range(0xE000, 0x1900).Concat(Enumerable.Range(0x4E00, 0x5000)).Select(c => (char)c)
                .Prepend((char)(control < 0x20 ? 0x2400 + control : 0x2426));
    }
}
