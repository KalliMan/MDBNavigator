using MDBNavigator.Providers.Abstractions;
using System.Globalization;

namespace MDBNavigator.Providers.PostgreSQL
{
    // How PostgreSQL's text of a column's values is brought to the shared form (PostgresCopyText).
    internal enum PostgresCopyForm
    {
        // As it is.
        Plain, Boolean, Binary, Instant,
        // char(n): filled up with blanks.
        Char
    }

    // Reads the rows of COPY ... TO STDOUT in its text format: a line per row, a tab between two values, \N for NULL, and a
    // backslash before what would be mistaken for one of these. A line break in a value is written \n, so a real one always
    // ends a row. The values come out near their shared form; SharedValue.Read does the rest. It reads from a TextReader, so it is
    // tested without a database. The text must be written with PostgresTransferReader.SessionSettingsSql.
    internal sealed class PostgresCopyText
    {
        // Characters of a row as COPY writes it. A row is held in memory whole, as text and once more in the writing half, and two
        // copies can run at once. The same number as MySqlTableCopySql.MaxRowBytes; a bytea has two characters a byte.
        internal const int MaxRowChars = 32 * 1024 * 1024;

        private const int FirstBufferChars = 64 * 1024;

        private readonly TextReader _reader;
        private readonly IReadOnlyList<PostgresCopyForm> _forms;
        private readonly int _maxRowChars;
        // What was read and not given out yet: from _start to _end.
        private char[] _buffer;
        private int _start;
        private int _end;

        // forms: one for each column of the COPY. maxRowChars, bufferChars: other numbers than the constants in tests only.
        public PostgresCopyText(TextReader reader, IReadOnlyList<PostgresCopyForm> forms, int maxRowChars = MaxRowChars, int bufferChars = FirstBufferChars)
        {
            _reader = reader;
            _forms = forms;
            _maxRowChars = maxRowChars;
            _buffer = new char[bufferChars];
        }

        // The rows given out so far.
        public long Rows { get; private set; }

        // The next row's values, null for NULL. Null after the last row.
        public async ValueTask<string?[]?> NextAsync(CancellationToken ct)
        {
            // Up to here the unfinished row is known to have no end.
            var searched = _start;
            while (true)
            {
                var length = _buffer.AsSpan(searched, _end - searched).IndexOf('\n');
                if (length >= 0)
                {
                    var end = searched + length;
                    if (end - _start > _maxRowChars)
                    {
                        throw TooLong();
                    }
                    var row = Values(_buffer.AsSpan(_start, end - _start));
                    _start = end + 1;
                    Rows++;
                    return row;
                }
                searched = MakeRoom();
                var read = await _reader.ReadAsync(_buffer.AsMemory(_end), ct);
                if (read == 0)
                {
                    // PostgreSQL ends every row with a line break, the last one too.
                    return _end == _start ? null : throw new InvalidDataException("The last row of the copy has no end.");
                }
                _end += read;
            }
        }

        // Moves the unfinished row to the front, and takes a bigger buffer when it fills this one. Returns where to go on searching.
        private int MakeRoom()
        {
            if (_start > 0)
            {
                _buffer.AsSpan(_start, _end - _start).CopyTo(_buffer);
                _end -= _start;
                _start = 0;
            }
            if (_end > _maxRowChars)
            {
                throw TooLong();
            }
            if (_end == _buffer.Length)
            {
                // One more than a row may have, for its line break.
                Array.Resize(ref _buffer, (int)Math.Min(_buffer.Length * 2L, _maxRowChars + 1L));
            }
            return _end;
        }

        private InvalidScriptException TooLong() => new(string.Create(CultureInfo.InvariantCulture,
            $"Row {Rows + 1} is too long: as text it has more than {_maxRowChars:N0} characters, the most that a copy to another database type takes in a row (binary data has two a byte)."));

        private string?[] Values(ReadOnlySpan<char> line)
        {
            var values = new string?[_forms.Count];
            for (var i = 0; i < values.Length; i++)
            {
                var tab = line.IndexOf('\t');
                if (tab < 0 != (i == values.Length - 1))
                {
                    throw new InvalidDataException("A row of the copy has another number of values than columns were asked for.");
                }
                var value = tab < 0 ? line : line[..tab];
                line = tab < 0 ? default : line[(tab + 1)..];
                values[i] = value is "\\N" ? null : Text(value, _forms[i]);
            }
            return values;
        }

        // What has no shared form (infinity, a year BC) comes out as it is, and SharedValue.Read refuses it.
        private static string Text(ReadOnlySpan<char> value, PostgresCopyForm form) => form switch
        {
            PostgresCopyForm.Boolean => value switch { "t" => "true", "f" => "false", _ => Unescape(value) },
            // \\x0aff, its backslash escaped. In capitals at once: a second text of a long value would cost its memory again.
            PostgresCopyForm.Binary when value.StartsWith(@"\\x") => string.Create(value.Length - 3, value[3..], static (text, digits) => digits.ToUpperInvariant(text)),
            // The session's time zone is UTC, and PostgreSQL writes no minutes for an offset of whole hours.
            PostgresCopyForm.Instant when value.EndsWith("+00") => $"{value}:00",
            // The blanks that fill it up. PostgreSQL itself doesn't count blanks at the end of a char.
            PostgresCopyForm.Char => Unescape(value.TrimEnd(' ')),
            _ => Unescape(value)
        };

        private static string Unescape(ReadOnlySpan<char> value)
        {
            var backslash = value.IndexOf('\\');
            if (backslash < 0)
            {
                return new string(value);
            }
            // At most as long as before.
            var text = new char[value.Length];
            var length = 0;
            while (backslash >= 0)
            {
                value[..backslash].CopyTo(text.AsSpan(length));
                length += backslash;
                // PostgreSQL never writes a backslash without a character behind it. It writes these six letters; anything else
                // stands for itself (a backslash).
                text[length++] = value[backslash + 1] switch
                {
                    'b' => '\b',
                    'f' => '\f',
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    'v' => '\v',
                    var other => other
                };
                value = value[(backslash + 2)..];
                backslash = value.IndexOf('\\');
            }
            value.CopyTo(text.AsSpan(length));
            return new string(text, 0, length + value.Length);
        }
    }
}
