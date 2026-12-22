using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.MySql
{
    // What the runner needs to know about a statement before it decides how to stop it, and how to count what it changed.
    internal static partial class MySqlStatementRules
    {
        // At most this many names are looked up, so the query to the catalog stays small.
        private const int MaxNames = 500;

        private static readonly FrozenSet<string> Reads = FrozenSet.ToFrozenSet(["SELECT", "WITH", "TABLE", "VALUES"]);

        // Words of a kind of statement that can't change how a later one is read (its quotes, its names, the role it runs as).
        // A list that fails safe: what isn't on it means "read on".
        private static readonly FrozenSet<string> KeepsSessionWords = FrozenSet.ToFrozenSet(
            ("SELECT WITH TABLE VALUES SHOW DESCRIBE DESC EXPLAIN USE INSERT REPLACE UPDATE DELETE LOAD BEGIN START COMMIT ROLLBACK SAVEPOINT "
            + "RELEASE LOCK UNLOCK CREATE ALTER DROP TRUNCATE ANALYZE PREPARE DEALLOCATE").Split(' '));

        // The statements that really count rows: for anything else a 0 means "no count".
        private static readonly FrozenSet<string> CountsRows = FrozenSet.ToFrozenSet(["INSERT", "REPLACE", "UPDATE", "DELETE", "LOAD", "WITH"]);

        // SET @a = 1, and nothing more: a comma could bring in sql_mode.
        [GeneratedRegex(@"\ASET\s+@(?!@)[^,]*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex SetsOneUserVariable();

        // Whether a statement that reaches the row limit may be stopped (KILL QUERY). Stopping makes the server undo what the
        // statement has done, silently on InnoDB, so it is allowed only when the app knows that this undoes nothing: a read
        // that calls no function of the database's own (it could write), reads no view (it could call one) and locks nothing.
        // INSERT and REPLACE aren't checked: after SELECT they can only be the functions of those names. When in doubt the
        // answer is no, and the runner reads the remaining rows away instead, which only costs time.
        // The views are the runner's to look up, because they need the catalog.
        public static bool MayBeStopped(MySqlStatement statement) =>
            statement.LeadingWords.Count > 0
            && Reads.Contains(statement.LeadingWords[0])
            && !statement.HasAssignment
            && !statement.HasSemicolon
            && !statement.HasExecutableComment
            && !statement.HasUnknownCall
            // FOR UPDATE and the two kinds of share lock keep their locks only for the rows read so far.
            && !statement.Names.Contains("UPDATE")
            && !statement.Names.Contains("DELETE")
            && !statement.Names.Contains("SHARE")
            && !statement.Names.Contains("SQL_CALC_FOUND_ROWS")
            // The runner looks the names up with parameters, and the driver doubles a backslash in them. A server with
            // NO_BACKSLASH_ESCAPES then reads two where there is one, and wouldn't find the view of that name.
            && !statement.Names.Any(name => name.Contains('\\'))
            && statement.Names.Count <= MaxNames;

        // Whether what follows this statement in the script is still read as the splitter read it: the statements before the
        // one that reaches the limit must all be of a kind that can't change the session's mode, names or role (SET sql_mode,
        // SET ROLE, SET NAMES, CALL and EXECUTE can). Without a semicolon and an executable comment, which hide more than one.
        public static bool KeepsSession(MySqlStatement statement) =>
            statement.LeadingWords.Count > 0
            && !statement.HasSemicolon
            && !statement.HasExecutableComment
            && (KeepsSessionWords.Contains(statement.LeadingWords[0]) || SetsOneUserVariable().IsMatch(statement.Text[statement.Start..]));

        private const string Name = @"(?:`(?:[^`]|``)*`|'[^']*'|""[^""]*""|[\w$.%-]+)";

        // CREATE ... PROCEDURE, FUNCTION, TRIGGER, EVENT or (MariaDB) PACKAGE. LeadingWords isn't enough: a DEFINER takes up to
        // three words. One with a comment between these words isn't recognised; then only the hint or the place is missing.
        [GeneratedRegex(@"\ACREATE\s+(?:OR\s+REPLACE\s+)?(?:DEFINER\s*=\s*" + Name + @"(?:\s*@\s*" + Name + @")?(?:\s*\(\s*\))?\s*)?"
            + @"(?:AGGREGATE\s+)?(?:PROCEDURE|FUNCTION|TRIGGER|EVENT|PACKAGE)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex CreateRoutine();

        public static bool CreatesRoutine(MySqlStatement statement) => CreateRoutine().IsMatch(statement.Text[statement.Start..]);

        // INSERT INTO t (: the one bracket after a name of the user's that is no call.
        [GeneratedRegex(@"\A(?:INSERT|REPLACE)\s+(?:(?:LOW_PRIORITY|HIGH_PRIORITY|DELAYED|IGNORE|INTO)\s+)*" + Name + @"(?:\s*\.\s*" + Name + @")?\s*\(",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex InsertColumns();

        // The script's own question about the last statement's warnings. The list stays as it was, and asking again would show it twice.
        public static bool AsksForWarnings(MySqlStatement statement) => statement.LeadingWords is ["GET", ..]
            or ["SHOW", "WARNINGS" or "ERRORS" or "COUNT", ..];

        // Asking the server for a statement's warnings sets ROW_COUNT() to -1, so it isn't done when the next statement may read
        // it: a missing warning is better than a wrong number in the user's table. After a result set ROW_COUNT() is -1 anyway,
        // except after a CALL or an EXECUTE (in any place: MariaDB has SET STATEMENT ... FOR CALL).
        public static bool MayAskForWarnings(MySqlStatement statement, bool hadResultSet, MySqlStatement? next)
            => next is null
                || (hadResultSet && !statement.HasSemicolon && !statement.Names.Contains("CALL") && !statement.Names.Contains("EXECUTE"))
                || !MayReadRowCount(next);

        // By name, or inside what it calls. A trigger or a view that reads the count of the statement before isn't seen.
        private static bool MayReadRowCount(MySqlStatement statement)
        {
            // The body isn't run, and what follows it under the same DELIMITER reads the count of the CREATE.
            if (CreatesRoutine(statement))
            {
                return false;
            }
            if (statement.Names.Contains("ROW_COUNT") || statement.Names.Contains("CALL") || statement.Names.Contains("EXECUTE"))
            {
                return true;
            }
            return statement.HasUnknownCall && statement.LeadingWords switch
            {
                ["INSERT" or "REPLACE", ..] => InsertColumns().Match(statement.Text, statement.Start, statement.Text.Length - statement.Start) is not { Success: true } columns
                    || statement.LastUnknownCall >= columns.Index + columns.Length,
                // These can't call a function of the database's own, only a CREATE TABLE ... SELECT can.
                ["ALTER" or "DROP", ..] => false,
                ["CREATE", ..] => statement.Names.Contains("SELECT") || statement.Names.Contains("VALUES"),
                _ => true
            };
        }

        // MariaDB keeps the warnings of the statement before when this one reads no table (SELECT 1, VALUES, CALL). These functions
        // have a FROM of their own: EXTRACT(YEAR FROM d).
        private static readonly string[] NoTableAfterFrom = ["DUAL", "EXTRACT", "TRIM", "SUBSTRING", "SUBSTR", "MID"];

        // Not an INSERT or REPLACE (with RETURNING it has a result set): it clears the list, whatever it reads.
        public static bool MayKeepOldWarnings(MySqlStatement statement)
            => statement.LeadingWords is not ["INSERT" or "REPLACE", ..]
                && (!statement.Names.Contains("FROM") || NoTableAfterFrom.Any(statement.Names.Contains));

        // These clear the server's list of warnings at their start, so when the driver reports none after one, none are left. Not for
        // a text with several statements: the last may be one that keeps the list.
        public static bool ClearsWarnings(MySqlStatement statement)
            => !statement.HasSemicolon && statement.LeadingWords is ["INSERT" or "REPLACE" or "UPDATE" or "DELETE" or "LOAD", ..];

        // The reader's count, or -1 when it is 0 and the statement doesn't count rows: the driver says 0 for SET and DDL, and
        // the Messages tab should say "Done" for them.
        public static int RecordsAffected(MySqlStatement statement, int affected) =>
            affected == 0 && !(statement.LeadingWords.Count > 0 && CountsRows.Contains(statement.LeadingWords[0])) ? -1 : affected;
    }
}
