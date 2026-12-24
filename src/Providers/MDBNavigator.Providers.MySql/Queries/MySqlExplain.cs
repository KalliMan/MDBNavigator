using MDBNavigator.Providers.Abstractions;
using System.Text.Json;

namespace MDBNavigator.Providers.MySql
{
    // What a plan request may hold, and what is sent for it. Pure, so it has unit tests; MySqlQueryRunner.StreamPlan talks to
    // the server. Rules (spec, "Plan viewer (2.10h)"):
    // - Exactly one statement, with no ; inside it (under another DELIMITER it can be several, and the server would run them
    //   all) and no executable comment (/*! … */ can hide a statement of another kind from these rules).
    // - Explain takes a query (SELECT, WITH, TABLE, VALUES, also in brackets) or a change (INSERT, UPDATE, DELETE, REPLACE);
    //   Explain Analyze only a query, and not one with INTO OUTFILE or INTO DUMPFILE: MariaDB's ANALYZE writes the file.
    // - Both servers can run a function of the user's while they only plan: MySQL a subquery of constants, MariaDB also a
    //   function with constant arguments, a derived table, an IN list's subquery, and that for EXPLAIN UPDATE too. So a plan
    //   is read inside a transaction. A read-only one refuses every change to a table or a sequence (also to MyISAM, Aria and
    //   MEMORY tables, a temporary table made by a function and a sequence's NEXTVAL); not a file a function writes, or its
    //   SET GLOBAL. Both servers refuse to explain a change in it, and MariaDB a SELECT … FOR UPDATE. So a statement with the
    //   word UPDATE or DELETE (a change, FOR UPDATE, MySQL's WITH … DELETE) is explained in an ordinary transaction, which the
    //   run's reset rolls back: what a function writes to a table without transactions while the server plans such a
    //   statement stays, and the sequence values it takes stay used. Explain Analyze is always read-only.
    internal static class MySqlExplain
    {
        public const string NoStatementMessage = "There is no statement to explain.";
        public const string SeveralStatementsMessage = "Explain works on one statement at a time. Select the statement you want to explain.";
        public const string AlreadyExplainMessage = "This is already an EXPLAIN statement. Remove EXPLAIN to see its plan here, or use Run.";
        public const string NotExplainableMessage =
            "Explain works on SELECT, WITH, TABLE, VALUES, INSERT, UPDATE, DELETE and REPLACE. Select the statement you want to explain, or use Run for this one.";
        public const string ExecutableCommentMessage =
            "Explain doesn't take executable comments (/*! … */), which can hide a statement of another kind. Remove the comment, or keep only what is inside it.";
        public const string NotForAnalyzeMessage =
            "Explain Analyze runs the statement, so it takes only queries: SELECT, WITH, TABLE and VALUES. Use Explain for this one, which shows the plan without running it.";
        public const string WritesFileMessage =
            "Explain Analyze runs the query, and INTO OUTFILE or INTO DUMPFILE would write a file on the database server. Leave the INTO part out, or use Explain.";
        public const string NoIteratorPlanMessage =
            "MySQL has no plan of this UPDATE or DELETE in the format the plan viewer reads: it runs a statement on one table without the executor that format describes. "
            + "Run EXPLAIN FORMAT=TRADITIONAL followed by the statement to see its plan as a table.";

        public static string NeedsNewerMySqlMessage(MySqlServerInfo server) =>
            $"The plan viewer needs MySQL 8.3 or later, whose EXPLAIN has the JSON format it reads. This server is {server.ProductName}. Run EXPLAIN followed by the statement instead.";

        // MySQL's operation for a statement its newer executor doesn't run: a single-table UPDATE or DELETE in 8.4 and 9.7.
        private const string NotExecutable = "<not executable by iterator executor>";

        // Statement: the user's own, for the error's place. Text: what is sent. Setup: what goes first, in one round trip.
        public sealed record Request(MySqlStatement Statement, string Text, string Setup, bool ReadOnly);

        public static Request Check(IReadOnlyList<MySqlStatement> statements, bool analyze, MySqlServerInfo server)
        {
            if (statements.Count == 0)
            {
                throw new InvalidScriptException(NoStatementMessage);
            }
            var statement = statements[0];
            if (statements.Count > 1 || statement.HasSemicolon)
            {
                throw new InvalidScriptException(SeveralStatementsMessage);
            }
            if (statement.HasExecutableComment)
            {
                throw new InvalidScriptException(ExecutableCommentMessage);
            }

            var first = statement.LeadingWords.Count > 0 ? statement.LeadingWords[0] : "";
            if (first is "EXPLAIN" or "DESCRIBE" or "DESC")
            {
                throw new InvalidScriptException(AlreadyExplainMessage);
            }
            var isQuery = first is "SELECT" or "WITH" or "TABLE" or "VALUES";
            if (!isQuery && first is not ("INSERT" or "UPDATE" or "DELETE" or "REPLACE"))
            {
                throw new InvalidScriptException(NotExplainableMessage);
            }
            if (analyze && !isQuery)
            {
                throw new InvalidScriptException(NotForAnalyzeMessage);
            }
            // Names also holds quoted names, so a column `outfile` is refused too; that only costs a message.
            if (analyze && (statement.Names.Contains("OUTFILE") || statement.Names.Contains("DUMPFILE")))
            {
                throw new InvalidScriptException(WritesFileMessage);
            }
            if (!server.HasPlanFormat)
            {
                throw new InvalidScriptException(NeedsNewerMySqlMessage(server));
            }

            var readOnly = analyze || (isQuery && !statement.Names.Contains("UPDATE") && !statement.Names.Contains("DELETE"));
            // MySQL 8.4 writes version 1 by default, and its ANALYZE refuses that (1235); 9.5 and later write version 2 anyway.
            var setup = (server.IsMariaDb ? "" : "SET SESSION explain_json_format_version = 2; ")
                + (readOnly ? "START TRANSACTION READ ONLY" : "START TRANSACTION");
            // A blank, not a line break: the server's "at line 2" in an error counts from the start of what it was sent, as it does
            // for a statement of a script. A comment the statement starts with ends at its own line break.
            var prefix = !analyze ? "EXPLAIN FORMAT=JSON " : server.IsMariaDb ? "ANALYZE FORMAT=JSON " : "EXPLAIN ANALYZE FORMAT=JSON ";
            return new Request(statement, prefix + statement.Text, setup, readOnly);
        }

        // Whether MySQL answered with a plan of one step that says nothing. MySQL 8.4 puts the plan at the top, 9.x under query_plan.
        public static bool HasNoPlan(string json)
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                var top = document.RootElement;
                var root = top.ValueKind == JsonValueKind.Object && top.TryGetProperty("query_plan", out var plan) ? plan : top;
                return root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("operation", out var operation)
                    && operation.ValueKind == JsonValueKind.String
                    && operation.GetString() == NotExecutable
                    && !root.TryGetProperty("inputs", out _);
            }
            catch (JsonException)
            {
                // Not ours to judge: the viewer says it can't read it, and shows the text.
                return false;
            }
        }
    }
}
