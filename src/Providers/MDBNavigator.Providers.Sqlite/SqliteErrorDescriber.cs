using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite
{
    // SQLite's words, with a hint where the reason is this server's and not the statement's. Also says whether something was refused on purpose
    // (Classify, for the public demo's count) and where in the script the error is (SqliteErrorPlace).
    // Only for errors with the user's files: an error of the app's own database isn't recognised. SqliteNoPlaceException, SqliteFileChangedException
    // and SqliteFolderException aren't either: their messages are complete, and none of them is this user's doing, so none is counted.
    public sealed class SqliteErrorDescriber : IProviderErrorDescriber
    {
        internal const string ReadOnlyHint = "\nHINT: The SQLite files on this server can only be read. Temporary tables can be written.";

        internal const string DeniedHint = "\nHINT: A query on this server stays inside its file. So ATTACH, DETACH, VACUUM, CREATE VIRTUAL TABLE, "
            + "load_extension and most PRAGMAs are refused.";

        internal const string LockedHint = "\nHINT: Another program or user is changing this file. Try again in a moment.";

        internal const string InterruptedChangeHint = "\nHINT: A program was interrupted while it changed this file, and only a program that may write "
            + "can put it in order again. Open the file once with the program that writes it.";

        internal const string MemoryHint = "\nHINT: Other SQLite queries on this server are using up the memory it allows. Try again in a moment.";

        internal static readonly string PatternHint = $"\nHINT: A pattern may have up to {SqliteWork.MaxPatternBytes} bytes on this server.";

        // The answer to load_extension: a function's error, so it has the number 1. Everything else that is denied has 23.
        private const string Denied = "not authorized";

        // SQLite's own words for no memory. This provider's messages about memory name the setting and say what to do.
        private const string OutOfMemory = "out of memory";

        private const string PatternTooLong = "LIKE or GLOB pattern too complex";

        public bool Recognises(Exception exception) => exception is SqliteFileException;

        public bool IsCancellation(Exception exception)
            => exception is OperationCanceledException or SqliteFileException { SqliteErrorCode: raw.SQLITE_INTERRUPT };

        public string Describe(Exception exception) => exception.Message + (exception is SqliteFileException error ? HintFor(error) : "");

        private static string HintFor(SqliteFileException error) => error switch
        {
            { SqliteExtendedErrorCode: raw.SQLITE_READONLY } => ReadOnlyHint,
            { SqliteExtendedErrorCode: raw.SQLITE_READONLY_ROLLBACK or raw.SQLITE_READONLY_RECOVERY } => InterruptedChangeHint,
            { SqliteErrorCode: raw.SQLITE_BUSY } => LockedHint,
            { SqliteErrorCode: raw.SQLITE_NOMEM } when error.Message.EndsWith(OutOfMemory, StringComparison.Ordinal) => MemoryHint,
            { SqliteErrorCode: raw.SQLITE_ERROR, Message: PatternTooLong } => PatternHint,
            _ => IsDenied(error) ? DeniedHint : ""
        };

        private static bool IsDenied(SqliteFileException error)
            => error is { SqliteErrorCode: raw.SQLITE_AUTH } or { SqliteErrorCode: raw.SQLITE_ERROR, Message: Denied };

        // Not counted, on purpose: a locked file (somebody else's doing), an interrupted change, a pattern that is too long, and a change to
        // SQLite's own tables ("table sqlite_master may not be modified"), which has the number 1 of every mistake.
        public DatabaseErrorKind Classify(Exception exception) => exception switch
        {
            SqliteFileException { SqliteExtendedErrorCode: raw.SQLITE_READONLY } => DatabaseErrorKind.PermissionDenied,
            SqliteFileException error when IsDenied(error) => DatabaseErrorKind.PermissionDenied,
            // A value that is too big; the memory; the statement's time (a Stop never gets here: the run is then cancelled).
            SqliteFileException { SqliteErrorCode: raw.SQLITE_TOOBIG or raw.SQLITE_NOMEM or raw.SQLITE_INTERRUPT } => DatabaseErrorKind.LimitReached,
            _ => DatabaseErrorKind.Other
        };

        public int? OffsetInScript(Exception exception, string script, StatementStarted statement)
            => exception is SqliteFileException { Place: { } place } && statement.Offset + place <= script.Length ? statement.Offset + place : null;
    }
}
