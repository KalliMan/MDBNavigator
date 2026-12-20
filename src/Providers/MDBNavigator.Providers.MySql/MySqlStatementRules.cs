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

        // The reader's count, or -1 when it is 0 and the statement doesn't count rows: the driver says 0 for SET and DDL, and
        // the Messages tab should say "Done" for them.
        public static int RecordsAffected(MySqlStatement statement, int affected) =>
            affected == 0 && !(statement.LeadingWords.Count > 0 && CountsRows.Contains(statement.LeadingWords[0])) ? -1 : affected;
    }
}
