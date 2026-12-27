using MongoDB.Bson;
using System.Globalization;

namespace MDBNavigator.Providers.MongoDb
{
    // Which of the two servers this is, and its version, from its answer to buildInfo. Everything that differs between MongoDB and
    // FerretDB asks here.
    internal sealed record MongoServerInfo(bool IsFerretDb, Version Version)
    {
        // "MongoDB 8.0", "FerretDB 2.7": only the parsed numbers, never the server's own text, which a server can fill with anything.
        // Without a number in the text, the name alone.
        internal string ProductName => Version.Major == 0 ? Name : $"{Name} {Version.Major}.{Version.Minor}";

        // Without the version.
        internal string Name => IsFerretDb ? "FerretDB" : "MongoDB";

        // FerretDB says in "version" which MongoDB it behaves like ("7.0.77"), and in "ferretdb" what it is ("v2.7.0").
        internal static MongoServerInfo Parse(BsonDocument buildInfo)
        {
            var ferretDb = buildInfo.GetValue("ferretdb", BsonNull.Value) as BsonDocument;
            var version = (ferretDb ?? buildInfo).GetValue("version", BsonNull.Value);
            return new MongoServerInfo(ferretDb is not null, ParseVersion(version.IsString ? version.AsString : ""));
        }

        // Two leading numbers, with or without a "v" before them; 0.0 when there are none.
        private static Version ParseVersion(string text)
        {
            var numbers = new int[2];
            var parts = text.TrimStart('v').Split('.', 3);
            for (var i = 0; i < Math.Min(2, parts.Length); i++)
            {
                var digits = parts[i].TakeWhile(char.IsAsciiDigit).Count();
                if (!int.TryParse(parts[i].AsSpan(0, digits), NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i])
                    || digits < parts[i].Length)
                {
                    break;
                }
            }
            return new Version(numbers[0], numbers[1]);
        }
    }
}
