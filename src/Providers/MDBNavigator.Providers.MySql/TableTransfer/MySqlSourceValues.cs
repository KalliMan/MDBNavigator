using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.MySql
{
    // What the server sent for a value, as the shared text. Pure, so it has unit tests.
    internal static class MySqlSourceValues
    {
        // Each says when bytes are no character; the usual ones put another character in their place.
        private static readonly UTF8Encoding Utf8 = new(false, true);
        private static readonly UnicodeEncoding Utf16 = new(bigEndian: true, false, true);
        private static readonly UnicodeEncoding Utf16LittleEndian = new(bigEndian: false, false, true);
        private static readonly UTF32Encoding Utf32 = new(bigEndian: true, false, true);

        // What MySqlSourceColumn.Check says of a text that the server converted. 0: all is there. 1: characters are lost.
        private const long Unchecked = 2;

        private const string NoCharacters = "it has bytes that are no character of its character set";
        private const string NoNumber = "it has a coordinate that is no number (NaN or infinity)";
        private const string NoPoints = "it has a part without points, or its bytes are no whole geometry";
        // One cause is known. What else the server may have, a value must not arrive as NULL.
        private const string NoText = "the server gives no text for it, as it does when the text would be longer than its max_allowed_packet";
        private const string NotNull = "the server gives NULL for it, although the column doesn't allow that";
        private const string TooLongToCheck = "the server can't check whether all its characters can be converted, because it is longer than the server's max_allowed_packet";

        // Of a value that isn't NULL. bytes: null when the server gave NULL for it all the same. check: what the server gave for
        // MySqlSourceColumn.Check. Exactly one of Text and Problem is null. Shown: the text for a message about a problem.
        internal static (string? Text, string? Problem, string? Shown) Read(MySqlSourceColumn column, byte[]? bytes, object? check)
        {
            // Before the text: of such a geometry MySQL gives no text, and MariaDB one with other numbers.
            if (column.Form == MySqlSourceForm.Geometry && GeometryProblem((byte[])check!) is { } wrong)
            {
                return (null, wrong, null);
            }
            if (bytes is null)
            {
                return (null, column.Check is null ? NotNull : NoText, null);
            }
            switch (column.Form)
            {
                case MySqlSourceForm.Bytes:
                    return (SharedValue.FromBytes(bytes), null, "");
                case MySqlSourceForm.Vector:
                    return (Vector(Encoding.ASCII.GetString(bytes)), null, "");
                case MySqlSourceForm.Timestamp:
                    var seconds = Encoding.ASCII.GetString(bytes);
                    return Instant(seconds) is { } instant ? (instant, null, "") : (null, "it isn't a moment", "0000-00-00 00:00:00");
                default:
                    var encoding = column.Form == MySqlSourceForm.UnicodeText ? EncodingOf(column.CharacterSet) : Utf8;
                    string text;
                    try
                    {
                        text = encoding.GetString(bytes);
                    }
                    catch (DecoderFallbackException)
                    {
                        return (null, NoCharacters, Encoding.GetEncoding(encoding.CodePage).GetString(bytes));
                    }
                    var lost = column.Form == MySqlSourceForm.ConvertedText ? Convert.ToInt64(check, CultureInfo.InvariantCulture) : 0;
                    if (lost != 0)
                    {
                        return (null, lost == Unchecked ? TooLongToCheck : NoCharacters, text);
                    }
                    var (value, problem) = SharedValue.Read(column.Shared.Type, text);
                    return (value, problem, text);
            }
        }

        private static Encoding EncodingOf(string characterSet) => characterSet switch
        {
            "ucs2" or "utf16" => Utf16,
            "utf16le" => Utf16LittleEndian,
            "utf32" => Utf32,
            _ => Utf8
        };

        // UNIX_TIMESTAMP's seconds ("1704164645.123456"). The server gives 0 for its zero date, and no timestamp is that moment: they
        // begin a second later.
        internal static string? Instant(string seconds)
        {
            var value = decimal.Parse(seconds, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
            return value == 0 ? null : SharedValue.FromInstant(new DateTimeOffset(DateTime.UnixEpoch.AddTicks((long)(value * TimeSpan.TicksPerSecond))));
        }

        // Why ST_AsText doesn't say what a geometry is, or null when it does. The server stores four bytes for the SRID, then the
        // well-known binary form. A loop and not a recursion: a collection of collections can be nested as deep as its bytes reach.
        // The text of a coordinate -0 is 0 on MariaDB, which is the same place.
        internal static string? GeometryProblem(ReadOnlySpan<byte> stored)
        {
            var at = 4;
            // Geometries that must still come.
            var left = 1L;
            while (left-- > 0)
            {
                // The byte order (1: the lowest byte first, as the servers store it), then the type.
                if (stored.Length - at < 5 || stored[at] != 1)
                {
                    return NoPoints;
                }
                var type = BinaryPrimitives.ReadUInt32LittleEndian(stored[(at + 1)..]);
                at += 5;
                uint count = 1;
                // Everything but a point begins with a number: of its points, rings or geometries.
                if (type != 1 && !ReadCount(stored, ref at, out count))
                {
                    return NoPoints;
                }
                switch (type)
                {
                    case 1 or 2:
                        if (PointsProblem(stored, ref at, count) is { } problem)
                        {
                            return problem;
                        }
                        break;
                    case 3 when count > 0:
                        for (; count > 0; count--)
                        {
                            if (!ReadCount(stored, ref at, out var points))
                            {
                                return NoPoints;
                            }
                            if (PointsProblem(stored, ref at, points) is { } inRing)
                            {
                                return inRing;
                            }
                        }
                        break;
                    // Several points, lines or polygons, and a collection, the only one that may be empty.
                    case 4 or 5 or 6 when count > 0:
                    case 7:
                        left += count;
                        break;
                    default:
                        return NoPoints;
                }
            }
            return at == stored.Length ? null : NoPoints;
        }

        private static bool ReadCount(ReadOnlySpan<byte> stored, ref int at, out uint count)
        {
            count = 0;
            if (stored.Length - at < 4)
            {
                return false;
            }
            count = BinaryPrimitives.ReadUInt32LittleEndian(stored[at..]);
            at += 4;
            return true;
        }

        private static string? PointsProblem(ReadOnlySpan<byte> stored, ref int at, uint count)
        {
            if (count == 0 || (stored.Length - at) / 16 < count)
            {
                return NoPoints;
            }
            for (var end = at + 16 * (int)count; at < end; at += 8)
            {
                if (!double.IsFinite(BinaryPrimitives.ReadDoubleLittleEndian(stored[at..])))
                {
                    return NoNumber;
                }
            }
            return null;
        }

        // Four bytes a number, the lowest first. The app writes the numbers: MySQL's own text has 6 digits. MariaDB's looks like this one.
        internal static string Vector(string hex)
        {
            var bytes = Convert.FromHexString(hex);
            var text = new StringBuilder("[");
            for (var i = 0; i + 4 <= bytes.Length; i += 4)
            {
                text.Append(i == 0 ? "" : ",").Append(SharedValue.FromSingle(BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i))));
            }
            return text.Append(']').ToString();
        }
    }
}
