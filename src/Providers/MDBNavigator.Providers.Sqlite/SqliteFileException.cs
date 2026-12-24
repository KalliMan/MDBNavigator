using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite
{
    // An error with a file of the folder: SQLite's own, or one of this provider's limits. The app's own database is a SQLite file too, and
    // its errors are the driver's SqliteException. So this type is what tells the two apart: SqliteErrorDescriber never answers for the
    // app's own, and the log names the two differently. Everything the provider does with a file throws this one.
    internal sealed class SqliteFileException : SqliteException
    {
        // message: for the user, complete but for a hint.
        // place: where in the statement's text the error is, an index in UTF-16 units; null when SQLite names no place.
        public SqliteFileException(string message, int errorCode, int extendedErrorCode, int? place = null) : base(message, errorCode, extendedErrorCode)
        {
            Place = place;
            // The log names only this number (LoggedError): the message can quote a value.
            Data["SQLite Error Code"] = extendedErrorCode;
        }

        // The driver adds this when SQLite's connection doesn't have the error.
        private const string MoreInformation = " For more information on this error code see https://www.sqlite.org/rescode.html";

        // One of this provider's own limits, in its own words. code: SQLite's for the same thing.
        public SqliteFileException(string message, int code) : this(message, code, code)
        {
        }

        public int? Place { get; }

        // The driver's exception, in SQLite's words alone. The number 1 is what most mistakes in the SQL and missing names have, and says
        // nothing; SQLite's own program leaves it out too. An extended number that only starts from it, such as 257, stays.
        internal static SqliteFileException From(SqliteException error, int? place = null)
        {
            if (error is SqliteFileException own)
            {
                return own;
            }
            var before = $"SQLite Error {error.SqliteErrorCode}: '";
            const string after = "'.";
            var words = error.Message.StartsWith(before, StringComparison.Ordinal) && error.Message.EndsWith(after, StringComparison.Ordinal)
                ? error.Message[before.Length..^after.Length] : error.Message;
            if (words.EndsWith(MoreInformation, StringComparison.Ordinal))
            {
                words = words[..^MoreInformation.Length];
            }
            // The driver gives both numbers as the extended one when SQLite's connection doesn't have the error.
            var code = error.SqliteErrorCode & 0xff;
            return new SqliteFileException((error.SqliteExtendedErrorCode == raw.SQLITE_ERROR ? "" : $"Error {error.SqliteExtendedErrorCode}: ") + Shorten(words),
                code, error.SqliteExtendedErrorCode, place);
        }

        // SQLite quotes the word it doesn't understand, which can be megabytes long. The end stays too: it says what is wrong with the word.
        private static string Shorten(string message)
        {
            const int maxChars = 2000;
            const int endChars = 200;
            if (message.Length <= maxChars)
            {
                return message;
            }
            var start = maxChars - endChars;
            var end = message.Length - endChars;
            // Not in the middle of a character.
            return message[..(char.IsHighSurrogate(message[start - 1]) ? start - 1 : start)] + " … " + message[(char.IsLowSurrogate(message[end]) ? end + 1 : end)..];
        }
    }
}
