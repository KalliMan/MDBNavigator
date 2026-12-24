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

        // Where the users may write (Sqlite:AllowWrites): the same errors have another reason there.
        internal const string NotWritableHint = "\nHINT: This server may change its SQLite files, but its own system user may not write this one, or not into its folder. "
            + "That is for the administrator to change.";

        // SQLite says no more than "unable to open database file", whatever the reason was.
        internal const string CantOpenHint = "\nHINT: Another program has this file for itself, it was moved or deleted, or this server's own system user may not read it or not write into its folder.";

        internal const string LockedHint = "\nHINT: Another program or user is changing this file. Try again in a moment.";

        internal const string LockedForWritingHint = "\nHINT: Another program or user is reading or changing this file. Try again in a moment.";

        internal const string ChangedMeanwhileHint = "\nHINT: Another program or user changed the file after this transaction had read it. Run the script again; "
            + "a transaction that begins with BEGIN IMMEDIATE waits for its turn at once.";

        internal const string DiskFullHint = "\nHINT: The server's disk is full. What the statement changed is undone.";

        internal const string InterruptedChangeHint = "\nHINT: A program was interrupted while it changed this file, and only a program that may write "
            + "can put it in order again. Open the file once with the program that writes it.";

        internal const string MemoryHint = "\nHINT: Other SQLite queries on this server are using up the memory it allows. Try again in a moment.";

        internal static readonly string PatternHint = $"\nHINT: A pattern may have up to {SqliteWork.MaxPatternBytes} bytes on this server.";

        // The answer to load_extension: a function's error, so it has the number 1. Everything else that is denied has 23.
        private const string Denied = "not authorized";

        // SQLite's own words for no memory. This provider's messages about memory name the setting and say what to do.
        private const string OutOfMemory = "out of memory";

        // SQLITE_READONLY_DIRECTORY, which SQLitePCLRaw has no name for.
        private const int ReadOnlyDirectory = raw.SQLITE_READONLY | (6 << 8);

        // SQLite's own words; this provider's limit for the disk says it all itself.
        private const string DiskFull = "Error 13: database or disk is full";

        private const string PatternTooLong = "LIKE or GLOB pattern too complex";

        private readonly bool _allowWrites;

        public SqliteErrorDescriber(bool allowWrites = false)
        {
            _allowWrites = allowWrites;
        }

        public bool Recognises(Exception exception) => exception is SqliteFileException;

        public bool IsCancellation(Exception exception)
            => exception is OperationCanceledException or SqliteFileException { SqliteErrorCode: raw.SQLITE_INTERRUPT };

        public string Describe(Exception exception) => exception.Message + (exception is SqliteFileException error ? HintFor(error) : "");

        private string HintFor(SqliteFileException error) => error switch
        {
            { SqliteExtendedErrorCode: raw.SQLITE_READONLY } => _allowWrites ? NotWritableHint : ReadOnlyHint,
            // The folder: SQLite couldn't make the journal, or the files of WAL mode.
            { SqliteExtendedErrorCode: ReadOnlyDirectory } when _allowWrites => NotWritableHint,
            { SqliteExtendedErrorCode: raw.SQLITE_CANTOPEN } when _allowWrites && error.Message != SqliteFileConnection.MissingShmMessage => CantOpenHint,
            { SqliteExtendedErrorCode: raw.SQLITE_READONLY_ROLLBACK or raw.SQLITE_READONLY_RECOVERY } => InterruptedChangeHint,
            { SqliteExtendedErrorCode: raw.SQLITE_BUSY_SNAPSHOT } => ChangedMeanwhileHint,
            { SqliteErrorCode: raw.SQLITE_BUSY } => _allowWrites ? LockedForWritingHint : LockedHint,
            { SqliteErrorCode: raw.SQLITE_FULL, Message: DiskFull } => DiskFullHint,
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
