using System.Text;

namespace MDBNavigator.Workbench.Application.CsvImport
{
    // Reads CSV records (RFC 4180) from text, one at a time, without holding the file: the reader works through a 64 KB
    // buffer. Only ReadAsync is used on the underlying reader, because Kestrel refuses synchronous reads of a request body.
    //   - A quote opens a quoted value only as the first character of a field. Inside it, "" is a quote, and line breaks
    //     and delimiters are kept as they are. A quote elsewhere in an unquoted field is an ordinary character.
    //   - Line breaks are CRLF, LF or a lone CR, and each counts one line.
    //   - Empty lines (no characters outside quotes) are skipped. A line of delimiters only is a record of empty values.
    //   - A leading byte order mark is dropped.
    public sealed class CsvRecordReader
    {
        private enum State { FieldStart, Unquoted, Quoted, AfterQuote }

        private readonly TextReader _reader;
        private readonly char _delimiter;
        private readonly bool _inputIsCut;

        private readonly char[] _buffer = new char[64 * 1024];
        private int _position;
        private int _length;
        private bool _started;
        private bool _ended;

        // The 1-based line of the next character to read, and whether the character before it was a CR (so that a LF
        // right after it is the second half of CRLF and counts no line).
        private long _line = 1;
        private bool _previousWasCr;

        private readonly List<string> _fields = [];
        private readonly StringBuilder _field = new();

        // inputIsCut: the text is the start of a longer file; a record that the end of the text interrupts (inside quotes,
        // or without a final line break) is dropped instead of being an error.
        public CsvRecordReader(TextReader reader, char delimiter, bool inputIsCut)
        {
            _reader = reader;
            _delimiter = delimiter;
            _inputIsCut = inputIsCut;
        }

        // The 1-based file line where the record ReadAsync last returned (or is reading, when it throws) starts.
        public long RecordLine { get; private set; } = 1;

        // The next record's fields, or null at the end.
        public async ValueTask<string[]?> ReadAsync(CancellationToken ct = default)
        {
            if (_ended)
            {
                return null;
            }

            _fields.Clear();
            _field.Clear();
            var state = State.FieldStart;
            var inRecord = false;
            long recordChars = 0;

            while (true)
            {
                if (_position == _length)
                {
                    if (!await FillAsync(inRecord, ct))
                    {
                        _ended = true;
                        if (!inRecord)
                        {
                            return null;
                        }
                        // The text ends inside a record.
                        if (_inputIsCut)
                        {
                            return null;
                        }
                        if (state == State.Quoted)
                        {
                            throw new CsvFormatException($"Line {RecordLine}: a quoted value starts here and never ends.", RecordLine);
                        }
                        return EndRecord();
                    }
                    continue;
                }

                var c = _buffer[_position++];
                var afterCr = _previousWasCr;
                _previousWasCr = c == '\r';
                var isBreak = c == '\r' || (c == '\n' && !afterCr);
                if (isBreak)
                {
                    _line++;
                }

                if (!inRecord)
                {
                    // Between records: line breaks are blank lines. A LF after a CR is the rest of that CRLF.
                    if (isBreak || c == '\n')
                    {
                        continue;
                    }
                    inRecord = true;
                    RecordLine = _line;
                }

                // The line break that ends the record isn't part of its text.
                if ((!isBreak || state == State.Quoted) && ++recordChars > CsvImportLimits.MaxRecordChars)
                {
                    throw new CsvFormatException(
                        $"Line {RecordLine}: the row is longer than 1 MB, the most one row may hold. A quoted value that never ends causes this too.",
                        RecordLine);
                }
                if (c == '\0')
                {
                    throw new CsvFormatException($"Line {RecordLine} contains a NUL character, which PostgreSQL text can't hold.", RecordLine);
                }

                switch (state)
                {
                    case State.FieldStart:
                        if (c == '"')
                        {
                            state = State.Quoted;
                        }
                        else if (c == _delimiter)
                        {
                            EndField();
                        }
                        else if (isBreak)
                        {
                            return EndRecord();
                        }
                        else
                        {
                            state = State.Unquoted;
                            _field.Append(c);
                        }
                        break;

                    case State.Unquoted:
                        if (c == _delimiter)
                        {
                            EndField();
                            state = State.FieldStart;
                        }
                        else if (isBreak)
                        {
                            return EndRecord();
                        }
                        else
                        {
                            _field.Append(c);
                        }
                        break;

                    case State.Quoted:
                        if (c == '"')
                        {
                            state = State.AfterQuote;
                        }
                        else
                        {
                            _field.Append(c);
                        }
                        break;

                    case State.AfterQuote:
                        if (c == '"')
                        {
                            _field.Append('"');
                            state = State.Quoted;
                        }
                        else if (c == _delimiter)
                        {
                            EndField();
                            state = State.FieldStart;
                        }
                        else if (isBreak)
                        {
                            return EndRecord();
                        }
                        else
                        {
                            throw new CsvFormatException(
                                $"Line {RecordLine}: a closing quote must be followed by the delimiter or the end of the line.", RecordLine);
                        }
                        break;
                }
            }
        }

        private void EndField()
        {
            _fields.Add(_field.ToString());
            _field.Clear();
        }

        private string[] EndRecord()
        {
            EndField();
            return _fields.ToArray();
        }

        // false at the end of the text. A byte order mark at the very start is skipped.
        private async ValueTask<bool> FillAsync(bool inRecord, CancellationToken ct)
        {
            try
            {
                _length = await _reader.ReadAsync(_buffer.AsMemory(), ct);
            }
            catch (DecoderFallbackException)
            {
                // The line is where the record being read started: the decoder works on a whole block at a time, so
                // it can't say more exactly where the bad bytes are.
                var line = inRecord ? RecordLine : _line;
                throw new CsvFormatException($"Line {line} is not UTF-8 text. Save the file as UTF-8 (in Excel: CSV UTF-8) and try again.", line);
            }

            _position = 0;
            if (!_started)
            {
                _started = true;
                if (_length > 0 && _buffer[0] == CsvText.ByteOrderMark)
                {
                    _position = 1;
                }
            }
            return _length > 0;
        }
    }
}
