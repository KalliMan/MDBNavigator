using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using SQLitePCL;
using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace MDBNavigator.Providers.Sqlite
{
    // The plan of one statement: EXPLAIN QUERY PLAN, which prepares the statement and lists how SQLite would read the tables. It runs
    // nothing, so a statement that changes rows can be explained in a file that is only read. No costs, rows or times: SQLite tells none.
    internal static class SqliteExplain
    {
        public const string NoStatementMessage = "There is no statement to explain.";
        public const string SeveralStatementsMessage = "Explain works on one statement at a time. Select the statement you want to explain.";
        public const string AlreadyExplainMessage = "This is already an EXPLAIN statement. Remove EXPLAIN to see its plan here, or use Run.";
        public const string NotExplainableMessage =
            "Explain works on SELECT, WITH, VALUES, INSERT, UPDATE, DELETE and REPLACE. Select the statement you want to explain, or use Run for this one.";
        public const string NoAnalyzeMessage = "SQLite has no Explain Analyze: it can't measure a statement's steps. Use Explain, which shows the steps without running the statement.";

        // More would only hold up the browser, which draws a row for each. A query of views on views can have millions.
        internal const int MaxSteps = 5_000;

        // The action of a foreign key (ON DELETE CASCADE, ...) is a trigger of SQLite's own, which it lists without a name.
        internal const string ForeignKeyAction = "-- FOREIGN KEY ACTION";

        // A blank at the end, not a line break: errors have a place, not a line, and Prepare takes the prefix off.
        internal const string Prefix = "EXPLAIN QUERY PLAN ";

        // Names stay readable, and the text is about as long as SQLite's. It is never put into HTML as it is.
        private static readonly JsonWriterOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        // The statement that can be explained, or InvalidScriptException with what to do instead. SQLite itself takes EXPLAIN QUERY PLAN in
        // front of anything, but lists nothing for a CREATE or a BEGIN, and some PRAGMAs work already while they are prepared.
        public static SqliteStatement Check(IReadOnlyList<SqliteStatement> statements, bool analyze)
        {
            if (analyze)
            {
                throw new InvalidScriptException(NoAnalyzeMessage);
            }
            if (statements.Count == 0)
            {
                throw new InvalidScriptException(NoStatementMessage);
            }
            if (statements.Count > 1)
            {
                throw new InvalidScriptException(SeveralStatementsMessage);
            }
            return statements[0].FirstWord switch
            {
                "SELECT" or "WITH" or "VALUES" or "INSERT" or "UPDATE" or "DELETE" or "REPLACE" => statements[0],
                "EXPLAIN" => throw new InvalidScriptException(AlreadyExplainMessage),
                _ => throw new InvalidScriptException(NotExplainableMessage)
            };
        }

        // On the thread of the work. The plan as JSON: a list of { id, parent, detail }, each step after the one it belongs to; parent 0 is
        // the statement. detail is SQLite's text, which the UI reads (sqlitePlan.ts).
        public static string Read(SqliteWork work, SqliteStatement statement, int? timeoutSeconds, int? maxRowBytes)
        {
            // Hardly ever ends a plan: preparing takes nearly all of its time, and nothing interrupts that. The run's own limit does.
            work.StartClock(timeoutSeconds);
            try
            {
                var plan = Read(work, statement.Text, maxRowBytes);
                return work.ReadWithoutLock is { HasChanged: true } ? throw new SqliteFileChangedException() : plan;
            }
            // A half-changed file can also look like a damaged one.
            catch (SqliteFileException) when (work.ReadWithoutLock is { HasChanged: true })
            {
                throw new SqliteFileChangedException();
            }
            // A text in the statement. The same words as for a run (SqliteScriptRun).
            catch (SqliteFileException ex) when (ex.SqliteErrorCode == raw.SQLITE_TOOBIG)
            {
                throw new SqliteFileException($"{ex.Message}. A value, or a row that is sorted or grouped, may have up to {CutCellText.Size(work.Options.MaxValueBytes)} in this statement: "
                    + "this server's Sqlite:MaxValueBytes, or less with many columns, LIKE, GLOB or other function calls (Sqlite:MaxMemoryBytes).", raw.SQLITE_TOOBIG);
            }
        }

        private static string Read(SqliteWork work, string sql, int? maxRowBytes)
        {
            // The plan also lists the steps of the triggers that the statement fires. Without it they are missing and nothing else is wrong, so the
            // answer isn't looked at.
            raw.sqlite3_db_config(work.Database, raw.SQLITE_DBCONFIG_TRIGGER_EQP, 1, out _);
            using var prepared = work.Prepare(Encoding.UTF8.GetBytes(Prefix + sql), Prefix.Length, out var rest);
            if (rest.Length > 0)
            {
                throw new InvalidScriptException(SeveralStatementsMessage);
            }

            var text = new ArrayBufferWriter<byte>();
            using var json = new Utf8JsonWriter(text, Json);
            json.WriteStartArray();
            // SQLite's numbers are places in its program, and each trigger's program counts from its start again. So the steps get new ones.
            var ids = new Dictionary<int, int> { [0] = 0 };
            var id = 0;
            while (true)
            {
                var result = raw.sqlite3_step(prepared);
                work.Must(result);
                if (result != raw.SQLITE_ROW)
                {
                    break;
                }
                if (++id > MaxSteps)
                {
                    throw new InvalidScriptException($"The plan has more than {MaxSteps} steps, too many to show. Explain a part of the statement, or use Run with EXPLAIN QUERY PLAN in front of it.");
                }
                var own = raw.sqlite3_column_int(prepared, 0);
                var parent = 0;
                var detail = raw.sqlite3_column_text(prepared, 3).utf8_to_string() ?? "";
                if (own == 0)
                {
                    // The start of a trigger's program: "-- TRIGGER name". What follows belongs to it.
                    ids.Clear();
                    detail = detail.Length == 0 ? ForeignKeyAction : detail;
                }
                else
                {
                    parent = ids.GetValueOrDefault(raw.sqlite3_column_int(prepared, 1));
                }
                ids[own] = id;

                json.WriteStartObject();
                json.WriteNumber("id", id);
                json.WriteNumber("parent", parent);
                json.WriteString("detail", detail);
                json.WriteEndObject();
                CheckSize(json.BytesCommitted + json.BytesPending, work.Options.MaxValueBytes, maxRowBytes);
            }
            json.WriteEndArray();
            json.Flush();
            return Encoding.UTF8.GetString(text.WrittenSpan);
        }

        // The names in a plan can be of any length. A cut JSON can't be read, so a plan over the limit is refused, as the other types' are.
        private static void CheckSize(long bytes, int maxValueBytes, int? maxRowBytes)
        {
            var limit = Math.Min(maxRowBytes ?? int.MaxValue, maxValueBytes);
            if (bytes > limit)
            {
                throw new InvalidScriptException($"The plan is larger than this server's limit of {CutCellText.Size(limit)} "
                    + (limit == maxRowBytes ? "per row (QueryExecution:MaxRowBytes)." : "per value (Sqlite:MaxValueBytes)."));
            }
        }
    }
}
