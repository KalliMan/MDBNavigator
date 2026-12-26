using MongoDB.Bson;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.MongoDb
{
    // The texts of ISODate, new Date and $date. Without a time zone they are UTC, in new Date too, where mongosh takes the time zone of
    // the computer it runs on: that would be this server's, which the user doesn't know.
    internal static partial class MongoDates
    {
        internal const string BadDate = "This isn't a date as MongoDB writes it, such as \"2026-01-31\" or \"2026-01-31T18:30:00Z\" (or with +02:00 instead of Z).";

        [GeneratedRegex(@"^([0-9]{4})-?([0-9]{2})-?([0-9]{2})(?:[T ]([0-9]{2})(?::?([0-9]{2})(?::?([0-9]{2})(?:\.([0-9]+))?)?)?(?:Z|([+-])([0-9]{2}):?([0-9]{2})?)?)?\z",
            RegexOptions.CultureInvariant)]
        private static partial Regex Pattern();

        // Null when it isn't one, or a day that doesn't exist (mongosh makes March 1 of February 30).
        internal static BsonDateTime? Read(string text)
        {
            if (text.Length > 40 || Pattern().Match(text) is not { Success: true } match)
            {
                return null;
            }
            int Part(int group) => match.Groups[group].Success ? int.Parse(match.Groups[group].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture) : 0;

            var (year, month, day) = (Part(1), Part(2), Part(3));
            var (hour, minute, second) = (Part(4), Part(5), Part(6));
            var (zoneHours, zoneMinutes) = (Part(9), Part(10));
            if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 59
                || zoneHours > 23 || zoneMinutes > 59)
            {
                return null;
            }
            // MongoDB keeps milliseconds; more digits are left out, as mongosh does.
            var milliseconds = match.Groups[7].Success ? int.Parse(match.Groups[7].Value.PadRight(3, '0').AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture) : 0;
            var local = new DateTime(year, month, day, hour, minute, second, milliseconds, DateTimeKind.Utc);
            var zone = (zoneHours * 60 + zoneMinutes) * (match.Groups[8].Value == "-" ? -1 : 1);
            // Not as a DateTime: the first day of year 1 minus an hour isn't one.
            return new BsonDateTime((local.Ticks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerMillisecond - zone * 60_000L);
        }
    }
}
