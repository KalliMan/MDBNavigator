using MDBNavigator.Providers.Abstractions.Queries;
using SQLitePCL;
using System.Collections.Frozen;

namespace MDBNavigator.Providers.Sqlite
{
    // How long a text or blob may be in one statement: for a user's script and for the rows of Edit Data.
    internal static class SqliteValueLimit
    {
        // What the app puts in front of a statement to count its values.
        private static readonly byte[] Explain = "EXPLAIN "u8.ToArray();

        // The instructions of SQLite's own program for a statement that can leave a value of any size behind: https://sqlite.org/opcode.html.
        private static readonly FrozenSet<string> KeepsAValue = new[]
        {
            "Column", "VColumn", "Function", "PureFunc", "Concat", "Cast", "Copy", "AggStep", "AggStep1", "AggInverse", "AggValue", "AggFinal",
            "MakeRecord", "RowData", "SorterData", "Insert", "IdxInsert", "SorterInsert",
        }.ToFrozenSet(StringComparer.Ordinal);

        // Functions whose time grows with the square of their values, so that no limit but a small one helps. MaxQuadraticBytes is how long
        // a value may be in a statement that calls one of them, less when it calls several. json_patch of two objects of 36 KB took 0.16 seconds.
        private static readonly FrozenSet<string> Quadratic = new[] { "json_patch", "jsonb_patch", "geopoly_overlap", "geopoly_within" }.ToFrozenSet(StringComparer.Ordinal);
        private const int MaxQuadraticBytes = 100_000;

        // LIKE and GLOB can try a pattern of 250 bytes at each character. As many times slower than others as this, about. GLOB counts
        // more: a class of characters is gone through one by one at each place, and several calls for one row run without a stop between.
        private const int LikeWeight = 10;
        private const int GlobWeight = 25;

        // SQLite calls the work's check only between rows. What a statement does for one row, or without any, it does in one go: 2,000
        // columns of 9 MB each took 18 GB before the check was called once. So the values get a limit that keeps all of them together
        // within the memory limit. The program that EXPLAIN lists tells how many there can be; EXPLAIN doesn't run it.
        // The same number bounds the time of one go, which nothing can interrupt: functions that take longer than others for a value count more.
        // Gives the limit it set. sql: the statement in UTF-8, prepared again by the caller. firstWord: in capitals.
        internal static int Set(SqliteWork work, byte[] sql, string firstWord)
        {
            var database = work.Database;
            raw.sqlite3_limit(database, raw.SQLITE_LIMIT_LENGTH, work.Options.MaxValueBytes);
            if (firstWord == "EXPLAIN")
            {
                // It only lists a program, and there is no EXPLAIN of an EXPLAIN.
                return work.Options.MaxValueBytes;
            }
            long values = 0;
            var quadratic = 0;
            using (var program = work.Prepare((byte[])[.. Explain, .. sql], Explain.Length, out _))
            {
                int result;
                while ((result = raw.sqlite3_step(program)) == raw.SQLITE_ROW)
                {
                    if (KeepsAValue.Contains(raw.sqlite3_column_text(program, 1).utf8_to_string()))
                    {
                        var (function, arguments) = Called(raw.sqlite3_column_text(program, 5).utf8_to_string());
                        // The JSON functions go through the whole text for each path they are given.
                        values += function.StartsWith("json", StringComparison.Ordinal) ? Math.Max(arguments, 1)
                            : function == "like" ? LikeWeight : function == "glob" ? GlobWeight : 1;
                        quadratic += Quadratic.Contains(function) ? 1 : 0;
                    }
                }
                work.Must(result);
            }
            var limit = (int)Math.Min(work.Options.MaxValueBytes, work.Options.MaxMemoryBytes / Math.Max(values, 1));
            if (quadratic > 0)
            {
                limit = Math.Min(limit, MaxQuadraticBytes / quadratic);
            }
            raw.sqlite3_limit(database, raw.SQLITE_LIMIT_LENGTH, limit);
            return limit;
        }

        // The error of a value over the limit that Set gave. The limit also counts a whole row while it is sorted or grouped.
        internal static SqliteFileException TooBig(SqliteFileException error, int limit)
            => new($"{error.Message}. A value, or a row that is sorted or grouped, may have up to {CutCellText.Size(limit)} in this statement: "
                + "this server's Sqlite:MaxValueBytes, or less with many columns, LIKE, GLOB or other function calls (Sqlite:MaxMemoryBytes).", raw.SQLITE_TOOBIG);

        // "json_extract(3)", as EXPLAIN writes a call: the name and the number of arguments. Empty for an instruction that calls nothing.
        internal static (string Function, int Arguments) Called(string? operand)
        {
            var open = operand?.IndexOf('(') ?? -1;
            return open > 0 && operand!.EndsWith(')') && int.TryParse(operand.AsSpan(open + 1, operand.Length - open - 2), out var arguments)
                ? (operand[..open], arguments) : ("", 0);
        }
    }
}
