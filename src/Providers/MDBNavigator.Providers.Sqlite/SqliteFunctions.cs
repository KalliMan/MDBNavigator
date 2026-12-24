using Microsoft.Data.Sqlite;
using SQLitePCL;
using System.Buffers;

namespace MDBNavigator.Providers.Sqlite
{
    // SQLite's own versions of these functions compare every place of one text with every character or place of another, in one call that
    // nothing can interrupt: trim(x, y) with two texts of 100 KB takes about 20 seconds, with 10 MB days. These give the same answers by the
    // same rules (SqliteFunctionsTests compares them) and ask now and then whether to stop. Only for a user's queries (SqliteWork).
    internal static class SqliteFunctions
    {
        // Pieces of work between two questions: some milliseconds.
        private const int StepsBetweenChecks = 1_000_000;

        // How many bytes SequenceEqual compares in the time of a step.
        private const int BytesPerStep = 16;

        // SQLITE_INNOCUOUS; the library has no name for it.
        private const int Innocuous = 0x200000;

        // As the built-in ones are registered. Otherwise a file couldn't be read whose index, view or generated column uses one of them.
        private const int Flags = raw.SQLITE_UTF8 | raw.SQLITE_DETERMINISTIC | Innocuous;

        // Kept in static fields: SQLite calls them for as long as a connection lives, and the garbage collector must not take them.
        // They must not throw: SQLite calls them from native code. Call sees to that.
        private static readonly delegate_function_scalar InstrFunction = (context, work, values) => Call(context, work, values, Instr);
        private static readonly delegate_function_scalar ReplaceFunction = (context, work, values) => Call(context, work, values, Replace);
        private static readonly delegate_function_scalar TrimFunction = (context, work, values) => Call(context, work, values, (c, v, s) => Trim(c, v, s, start: true, end: true));
        private static readonly delegate_function_scalar LtrimFunction = (context, work, values) => Call(context, work, values, (c, v, s) => Trim(c, v, s, start: true, end: false));
        private static readonly delegate_function_scalar RtrimFunction = (context, work, values) => Call(context, work, values, (c, v, s) => Trim(c, v, s, start: false, end: true));
        private static readonly delegate_function_scalar UnhexFunction = (context, work, values) => Call(context, work, values, Unhex);

        private delegate void Body(sqlite3_context context, sqlite3_value[] values, Steps steps);

        // mustStop: SqliteWork.MustStop. Called on the thread that runs the query.
        internal static void Register(sqlite3 database, Func<bool> mustStop)
        {
            var work = new Work(database, mustStop);
            Add("instr", 2, InstrFunction);
            Add("replace", 3, ReplaceFunction);
            Add("trim", 2, TrimFunction);
            Add("ltrim", 2, LtrimFunction);
            Add("rtrim", 2, RtrimFunction);
            Add("unhex", 2, UnhexFunction);

            void Add(string name, int arguments, delegate_function_scalar function)
                => SqliteException.ThrowExceptionForRC(raw.sqlite3_create_function(database, name, arguments, Flags, work, function), database);
        }

        private sealed record Work(sqlite3 Database, Func<bool> MustStop);

        private sealed class StoppedException : Exception;

        // Counts the work of one call.
        private sealed class Steps
        {
            private readonly Work _work;
            private long _left = StepsBetweenChecks;

            public Steps(Work work)
            {
                _work = work;
            }

            // The longest value a statement may make (SqliteScriptRun.LimitValues).
            public int ValueLimit => raw.sqlite3_limit(_work.Database, raw.SQLITE_LIMIT_LENGTH, -1);

            public void Take(int steps)
            {
                _left -= steps;
                if (_left <= 0)
                {
                    _left = StepsBetweenChecks;
                    if (_work.MustStop())
                    {
                        throw new StoppedException();
                    }
                }
            }
        }

        private static void Call(sqlite3_context context, object work, sqlite3_value[] values, Body body)
        {
            try
            {
                // Not the third one, of replace: it only counts when there is something to look for.
                if (raw.sqlite3_value_type(values[0]) == raw.SQLITE_NULL || raw.sqlite3_value_type(values[1]) == raw.SQLITE_NULL)
                {
                    raw.sqlite3_result_null(context);
                    return;
                }
                body(context, values, new Steps((Work)work));
            }
            catch (StoppedException)
            {
                raw.sqlite3_result_error_code(context, raw.SQLITE_INTERRUPT);
            }
            catch (OutOfMemoryException)
            {
                raw.sqlite3_result_error_nomem(context);
            }
            catch (Exception ex)
            {
                raw.sqlite3_result_error(context, ex.GetType().Name);
            }
        }

        // The first call makes a text of a number or a blob; the bytes come from the second, because a text can have zero characters in it.
        private static ReadOnlySpan<byte> Text(sqlite3_value value)
        {
            raw.sqlite3_value_text(value);
            return raw.sqlite3_value_blob(value);
        }

        // The library makes NULL of an empty span.
        private static void ResultText(sqlite3_context context, ReadOnlySpan<byte> text)
        {
            if (text.IsEmpty)
            {
                raw.sqlite3_result_text(context, "");
            }
            else
            {
                raw.sqlite3_result_text(context, text);
            }
        }

        private static void ResultBlob(sqlite3_context context, ReadOnlySpan<byte> blob)
        {
            if (blob.IsEmpty)
            {
                raw.sqlite3_result_zeroblob(context, 0);
            }
            else
            {
                raw.sqlite3_result_blob(context, blob);
            }
        }

        // Some of the built-in functions stop at a zero character, others don't.
        private static ReadOnlySpan<byte> UpToZero(ReadOnlySpan<byte> text) => text.IndexOf((byte)0) is >= 0 and var end ? text[..end] : text;

        private static bool ContinuesCharacter(byte b) => (b & 0xc0) == 0x80;

        // The length of the character that starts here. SQLite's rule, also for bytes that aren't UTF-8.
        private static int CharacterLength(ReadOnlySpan<byte> text)
        {
            var length = 1;
            if (text[0] >= 0xc0)
            {
                while (length < text.Length && ContinuesCharacter(text[length]))
                {
                    length++;
                }
            }
            return length;
        }

        // Counts characters, or bytes when both are blobs.
        private static void Instr(sqlite3_context context, sqlite3_value[] values, Steps steps)
        {
            var isText = raw.sqlite3_value_type(values[0]) != raw.SQLITE_BLOB || raw.sqlite3_value_type(values[1]) != raw.SQLITE_BLOB;
            var text = isText ? Text(values[0]) : raw.sqlite3_value_blob(values[0]);
            var part = isText ? Text(values[1]) : raw.sqlite3_value_blob(values[1]);
            var place = 1;
            for (var i = 0; part.Length > 0; place++)
            {
                if (part.Length > text.Length - i)
                {
                    place = 0;
                    break;
                }
                if (IsAt(text, i, part, steps))
                {
                    break;
                }
                do
                {
                    i++;
                }
                while (isText && i < text.Length && ContinuesCharacter(text[i]));
            }
            raw.sqlite3_result_int(context, place);
        }

        private static bool IsAt(ReadOnlySpan<byte> text, int index, ReadOnlySpan<byte> part, Steps steps)
        {
            var isCandidate = text[index] == part[0];
            steps.Take(isCandidate ? 1 + part.Length / BytesPerStep : 1);
            return isCandidate && text.Slice(index, part.Length).SequenceEqual(part);
        }

        private static void Replace(sqlite3_context context, sqlite3_value[] values, Steps steps)
        {
            var text = Text(values[0]);
            var part = Text(values[1]);
            if (part.IsEmpty || part[0] == 0)
            {
                ResultText(context, text);
                return;
            }
            if (raw.sqlite3_value_type(values[2]) == raw.SQLITE_NULL)
            {
                raw.sqlite3_result_null(context);
                return;
            }
            var by = Text(values[2]);
            var limit = steps.ValueLimit;
            var result = new ArrayBufferWriter<byte>(text.Length + 1);
            var copied = 0;
            for (var i = 0; i <= text.Length - part.Length;)
            {
                if (!IsAt(text, i, part, steps))
                {
                    i++;
                    continue;
                }
                result.Write(text[copied..i]);
                result.Write(by);
                i += part.Length;
                copied = i;
                if (result.WrittenCount > limit)
                {
                    raw.sqlite3_result_error_toobig(context);
                    return;
                }
            }
            result.Write(text[copied..]);
            if (result.WrittenCount > limit)
            {
                raw.sqlite3_result_error_toobig(context);
                return;
            }
            ResultText(context, result.WrittenSpan);
        }

        private static void Trim(sqlite3_context context, sqlite3_value[] values, Steps steps, bool start, bool end)
        {
            var text = Text(values[0]);
            var characters = UpToZero(Text(values[1]));
            while (start && MatchLength(text, characters, steps, atEnd: false) is > 0 and var length)
            {
                text = text[length..];
            }
            while (end && MatchLength(text, characters, steps, atEnd: true) is > 0 and var length)
            {
                text = text[..^length];
            }
            ResultText(context, text);
        }

        // The length of the first of the characters that the text starts or ends with; 0: none.
        private static int MatchLength(ReadOnlySpan<byte> text, ReadOnlySpan<byte> characters, Steps steps, bool atEnd)
        {
            while (!text.IsEmpty && !characters.IsEmpty)
            {
                var length = CharacterLength(characters);
                // By its bytes: one "character" can be megabytes of continuation bytes, which are gone through at every place of the text.
                steps.Take(length);
                var character = characters[..length];
                if (atEnd ? text.EndsWith(character) : text.StartsWith(character))
                {
                    return length;
                }
                characters = characters[length..];
            }
            return 0;
        }

        // NULL when there is anything but pairs of digits and, between them, the characters to ignore.
        private static void Unhex(sqlite3_context context, sqlite3_value[] values, Steps steps)
        {
            var hex = UpToZero(Text(values[0]));
            var ignored = Text(values[1]);
            var result = new byte[hex.Length / 2];
            var written = 0;
            while (!hex.IsEmpty)
            {
                if (!char.IsAsciiHexDigit((char)hex[0]))
                {
                    if (!Contains(ignored, ReadCharacter(ref hex), steps))
                    {
                        raw.sqlite3_result_null(context);
                        return;
                    }
                }
                else if (hex.Length >= 2 && char.IsAsciiHexDigit((char)hex[1]))
                {
                    result[written++] = (byte)(DigitValue(hex[0]) << 4 | DigitValue(hex[1]));
                    hex = hex[2..];
                }
                else
                {
                    raw.sqlite3_result_null(context);
                    return;
                }
            }
            ResultBlob(context, result.AsSpan(0, written));
        }

        private static int DigitValue(byte digit) => digit <= '9' ? digit - '0' : (digit | 0x20) - 'a' + 10;

        private static bool Contains(ReadOnlySpan<byte> characters, uint character, Steps steps)
        {
            while (!characters.IsEmpty)
            {
                var before = characters.Length;
                var found = ReadCharacter(ref characters) == character;
                // As in MatchLength: the bytes that were read, not one step.
                steps.Take(before - characters.Length);
                if (found)
                {
                    return true;
                }
            }
            return false;
        }

        // The first character, which is taken off the text. As sqlite3Utf8Read, also for bytes that aren't UTF-8.
        private static uint ReadCharacter(ref ReadOnlySpan<byte> text)
        {
            uint character = text[0];
            text = text[1..];
            if (character < 0xc0)
            {
                return character;
            }
            character = character switch
            {
                < 0xe0 => character & 0x1f,
                < 0xf0 => character & 0x0f,
                < 0xf8 => character & 0x07,
                < 0xfc => character & 0x03,
                < 0xfe => character & 0x01,
                _ => 0
            };
            while (!text.IsEmpty && ContinuesCharacter(text[0]))
            {
                character = (character << 6) + (uint)(text[0] & 0x3f);
                text = text[1..];
            }
            return character < 0x80 || (character & 0xfffff800) == 0xd800 ? 0xfffd : character;
        }
    }
}
