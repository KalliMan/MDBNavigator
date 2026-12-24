using MDBNavigator.Providers.Abstractions;
using MySqlConnector;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // The columns of the target that a copy neither writes nor fills, and whose value the server computes as it takes a row:
    // generated columns, and those with a default that is an expression (d date DEFAULT (now())). It says when it cuts or rounds a
    // result (decimal(10,2) as (price * qty) with four places): that is the column's own definition at work.
    // AreShortNamesSure: a note that gives only a column's name is about this table. Not sure with triggers, which write to other
    // tables, or with a quote in a column's name, with which one name can end like another's.
    internal sealed record MySqlComputedColumns(IReadOnlyCollection<string> Names, bool AreShortNamesSure, string Database, string Table);

    // How a value is written into an INSERT.
    internal enum MySqlValueForm
    {
        // Digits, as they are.
        Number,
        // In quotes: a date, a uuid. The text has neither a quote nor a backslash.
        Text,
        Double,
        Bytes,
        // Read as UNIX_TIMESTAMP's number, written as the moment in UTC (MySqlTableCopySql.UtcText).
        Timestamp
    }

    // The server refused a row, or would have changed a value of it. Message has the place in the server's words ("at row 12"), counted
    // over all rows. For an import, which names the line of its file: Row (from 1) and Column, when the server named them, and Text,
    // the message without the row. When the table has triggers the row can't be trusted: a statement of a trigger can fail too, and the
    // server then names a row of that statement.
    internal sealed class MySqlRowRefusedException(string message, Exception? inner, long? row, string? column, string text) : InvalidScriptException(message, inner)
    {
        public long? Row { get; } = row;
        public string? Column { get; } = column;
        public string Text { get; } = text;
    }

    // Adds rows to a table with INSERT statements of many rows each (spec, decision 12), for a table copy or an import.
    // - A statement has about TargetBytes, and never more than the server takes (max_allowed_packet).
    // - Bytes are hex literals, which the driver sends as they are: a million small rows take 11 s, 17 s with a parameter for each
    //   value (measured). Long ones are parameters, because hex doubles them.
    // - Any warning is a failure: strict mode refuses most values that don't fit, but some are only cut or rounded, with a note.
    //   One kind is not: a note about a column that the server computes (MySqlComputedColumns).
    // - The number of rows that the server counts must be the number sent.
    // The session needs strict mode, sql_notes, lc_messages en_US and a max_error_count that isn't 0 (PrepareAsync).
    internal sealed partial class MySqlRowWriter
    {
        // Returns how many warnings the server lists after a statement, for the constructor.
        // Without these two the server would not say that it changed a value. Both are as wanted on nearly every server; the second
        // MySQL refuses to a user without a privilege for it, and then the copy fails with the server's words.
        // wantsLongList: the table has computed columns, which can give a note for every row. A longer list means longer statements.
        public static async Task<int> PrepareAsync(MySqlConnection connection, bool wantsLongList, CancellationToken ct)
        {
            await using var read = new MySqlCommand("SELECT CAST(@@SESSION.max_error_count AS SIGNED)", connection) { CommandTimeout = 0 };
            var listed = Convert.ToInt64(await read.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
            await using var set = new MySqlCommand("SET SESSION sql_notes = 1" + (listed == 0 ? ", max_error_count = 64" : ""), connection) { CommandTimeout = 0 };
            await set.ExecuteNonQueryAsync(ct);
            if (wantsLongList)
            {
                try
                {
                    await using var longest = new MySqlCommand(string.Create(CultureInfo.InvariantCulture, $"SET SESSION max_error_count = {LongestList}"), connection) { CommandTimeout = 0 };
                    await longest.ExecuteNonQueryAsync(ct);
                    return LongestList;
                }
                // 1227, for which the driver has no name.
                catch (MySqlException ex) when (ex.Number == 1227)
                {
                    // MySQL wants a privilege for it. Then the statements have fewer rows.
                }
            }
            return listed == 0 ? 64 : (int)listed;
        }

        private const int LongestList = 65535;

        private const int TargetBytes = 1024 * 1024;
        private const int LongValue = 16 * 1024;
        // For the packet's own bytes.
        private const int Reserve = 1024;
        // "'latin1' is deprecated": about a word in the statement, not about a value.
        private const int Deprecated = 1287;
        // "Statement is unsafe … binlog_format = STATEMENT", for a trigger that fills an auto-increment column, say: about how the
        // server logs the statement, not about a value.
        private const int UnsafeToLog = 1592;
        // MySQL 9.7's "Combining the storage engines MyISAM and InnoDB is deprecated", for a trigger that writes to a MyISAM table: about
        // the tables. What stays there is said when the rows are undone (MySqlTableFill).
        private const int MixedEngines = 6414;
        // The places in the server's list that stay free of Deprecated and of notes about computed columns: one for each reason to
        // say UnsafeToLog, and to spare.
        private const int OtherWarnings = 32;
        // "Data truncated" and "Incorrect date value": what the servers say when they cut or round what a column computes
        // (tried on MySQL 8.4 and MariaDB 11.8).
        private const int Truncated = 1265;
        private const int WrongValue = 1292;

        private readonly MySqlConnection _connection;
        private readonly string _head;
        private readonly long _maxPacket;
        private readonly int _listed;
        private readonly bool _isMariaDb;
        private readonly MySqlComputedColumns? _computed;
        // Values that MySQL gives the warning Deprecated for: one each.
        private int _deprecated;
        private int _rowDeprecated;
        private readonly StringBuilder _sql = new();
        private readonly List<MySqlParameter> _parameters = [];
        // The parameters' bytes in the statement.
        private long _parameterBytes;
        private int _rows;
        // Where the row being written begins.
        private int _rowStart;
        private int _rowParameters;
        private long _rowParameterBytes;
        private int _nextParameter;

        // Old character sets, whose name in a CONVERT is a warning on MySQL (not on MariaDB). So many of them would fill the server's
        // list of warnings, and one about a changed value would not be in it.
        private static readonly HashSet<string> OldSets = new(StringComparer.OrdinalIgnoreCase) { "ucs2", "macroman", "macce", "dec8", "hp8", "utf8mb3" };

        // columns: the names, quoted. listed: what PrepareAsync returned. computed: null when the server computes none.
        public MySqlRowWriter(MySqlConnection connection, string table, IEnumerable<string> columns, long maxPacket, int listed, bool isMariaDb,
            MySqlComputedColumns? computed = null)
        {
            _computed = computed;
            _listed = listed;
            _isMariaDb = isMariaDb;
            _connection = connection;
            _head = $"INSERT INTO {table} ({string.Join(", ", columns)}) VALUES ";
            _maxPacket = maxPacket;
        }

        // Rows that the server has taken.
        public long Written { get; private set; }

        private volatile bool _hasSent;
        // Whether an INSERT was sent, so that the table's triggers may have run.
        public bool HasSent => _hasSent;

        public void BeginRow()
        {
            _rowStart = _sql.Length;
            _rowParameters = _parameters.Count;
            _rowParameterBytes = _parameterBytes;
            _rowDeprecated = _deprecated;
            _sql.Append('(');
        }

        public void Null() => Value("NULL");

        // An expression of our own, or digits.
        public void Value(string sql)
        {
            Separate();
            _sql.Append(sql);
        }

        public void Text(string text)
        {
            Separate();
            _sql.Append('\'').Append(text).Append('\'');
        }

        // As text: the server reads it to the same double, and only so keeps the sign of -0 (MySQL).
        public void Double(double value) => Text(value.ToString("R", CultureInfo.InvariantCulture));

        // characterSet: what the bytes are, when the column has another one. Without it the column takes them as its own.
        public void Bytes(byte[] value, string? characterSet)
        {
            Separate();
            if (characterSet is not null)
            {
                _deprecated += !_isMariaDb && OldSets.Contains(characterSet) ? 1 : 0;
                _sql.Append("CONVERT(");
            }
            if (value.Length <= LongValue)
            {
                _sql.Append("X'").Append(Convert.ToHexString(value)).Append('\'');
            }
            else
            {
                var name = string.Create(CultureInfo.InvariantCulture, $"@mdbnav_{_nextParameter++}");
                _sql.Append(name);
                _parameters.Add(new MySqlParameter(name, value));
                // _binary'…', in which the driver doubles a quote and a backslash.
                _parameterBytes += value.LongLength + 10 + value.AsSpan().Count((byte)'\'') + value.AsSpan().Count((byte)'\\');
            }
            if (characterSet is not null)
            {
                _sql.Append(" USING ").Append(characterSet).Append(')');
            }
        }

        private void Separate()
        {
            if (_sql.Length > _rowStart + 1)
            {
                _sql.Append(", ");
            }
        }

        // Sends the rows before this one when it doesn't fit with them, and this one too when it is long.
        public async Task EndRowAsync(CancellationToken ct)
        {
            _sql.Append(')');
            var size = Encoding.UTF8.GetByteCount(_head) + _sql.Length + _parameterBytes;
            // A computed column can give a note for each row, and every note has to be in the server's list.
            var isListFull = _deprecated >= Math.Max(1, _listed - OtherWarnings)
                || _computed is { } computed && (long)(_rows + 1) * computed.Names.Count + _deprecated > _listed - OtherWarnings;
            if (_rows > 0 && (size > Math.Min(TargetBytes, _maxPacket - Reserve) || isListFull))
            {
                var row = _sql.ToString(_rowStart, _sql.Length - _rowStart);
                var parameters = _parameters.GetRange(_rowParameters, _parameters.Count - _rowParameters);
                var parameterBytes = _parameterBytes - _rowParameterBytes;
                var deprecated = _deprecated - _rowDeprecated;
                // Without the comma.
                _sql.Length = _rowStart - 1;
                _parameters.RemoveRange(_rowParameters, parameters.Count);
                await FlushAsync(ct);
                _sql.Append(row);
                _parameters.AddRange(parameters);
                _parameterBytes = parameterBytes;
                _deprecated = deprecated;
                size = Encoding.UTF8.GetByteCount(_head) + _sql.Length + _parameterBytes;
            }
            if (size > _maxPacket - Reserve)
            {
                var limit = string.Create(CultureInfo.InvariantCulture, $"too long: the target server takes at most {_maxPacket:N0} bytes in one statement (max_allowed_packet).");
                throw new MySqlRowRefusedException(string.Create(CultureInfo.InvariantCulture, $"Row {Written + 1} is {limit}"), null, Written + 1, null, $"the row is {limit}");
            }
            _rows++;
            _sql.Append(',');
            if (size > TargetBytes)
            {
                // One long row. Not kept until the next one is read: that would be two of them in memory.
                await FlushAsync(ct);
            }
        }

        public async Task FlushAsync(CancellationToken ct)
        {
            if (_rows == 0)
            {
                return;
            }
            if (_sql[^1] == ',')
            {
                _sql.Length--;
            }

            var warnings = new List<MySqlError>();
            void Listen(object sender, MySqlInfoMessageEventArgs e) => warnings.AddRange(e.Errors);
            _connection.InfoMessage += Listen;
            int taken;
            try
            {
                await using var command = new MySqlCommand(_head + _sql, _connection) { CommandTimeout = 0 };
                command.Parameters.AddRange(_parameters.ToArray());
                _hasSent = true;
                taken = await command.ExecuteNonQueryAsync(ct);
            }
            // Not a lost connection or a stop, which the caller explains.
            catch (MySqlException ex) when (MySqlTableEditor.IsRefusal(ex) && !ct.IsCancellationRequested)
            {
                // A computed column's expression that fails on a value is an error, which names no column (a text used as a number).
                throw Refused("", new MySqlErrorDescriber().Describe(ex), _computed is not null && IsAboutAValue(ex) && !NamesAColumn(ex.Message) ? MayBeComputed : null, ex);
            }
            finally
            {
                _connection.InfoMessage -= Listen;
            }
            if (warnings.FirstOrDefault(warning => (int)warning.ErrorCode is not (Deprecated or UnsafeToLog or MixedEngines) && !IsAboutComputed(warning)) is { } first)
            {
                var hint = _computed is null ? null
                    : !NamesAColumn(first.Message) ? MayBeComputed
                    : ComputedNamed(first.Message) is { } column ? $"The target computes {Quote(column)} itself, but the app can't be sure that this is about it: the target has triggers, or a column name with a quote."
                    : null;
                // The server's text can have a value in it, so it isn't for the log: with an inner exception it stays out (LoggedError).
                throw Refused("The server would have changed a value. ", first.Message, hint,
                    new InvalidScriptException(string.Create(CultureInfo.InvariantCulture, $"Warning {(int)first.ErrorCode} after an INSERT.")));
            }
            if (warnings.Count >= _listed)
            {
                throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                    $"The target server gave more warnings than it lists (max_error_count is {_listed}), so the app can't tell whether it changed a value."));
            }
            if (taken != _rows)
            {
                throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture, $"The target took {taken} of {_rows} rows."));
            }
            Written += _rows;
            _rows = 0;
            _sql.Clear();
            _parameters.Clear();
            _parameterBytes = 0;
            _deprecated = 0;
        }

        // The server's words end with the column and the row: "for column 'total' at row 1", and MariaDB's sometimes with
        // "for column `db`.`table`.`total` at row 1". Only the end counts: a value quoted before it can hold anything.
        private bool IsAboutComputed(MySqlError warning)
        {
            if (_computed is not { } computed || (int)warning.ErrorCode is not (Truncated or WrongValue))
            {
                return false;
            }
            if (FullName().Match(warning.Message) is { Success: true } full)
            {
                return full.Groups[1].Value == computed.Database && full.Groups[2].Value == computed.Table && computed.Names.Contains(full.Groups[3].Value);
            }
            return computed.AreShortNamesSure && ComputedNamed(warning.Message) is not null;
        }

        // The computed column that the message ends with, by either spelling; null when it ends with none.
        private string? ComputedNamed(string message) => ColumnNamed(message) is { } name && _computed?.Names.Contains(name) == true ? name : null;

        private static string? ColumnNamed(string message) => FullName().Match(message) is { Success: true } full ? full.Groups[3].Value
            : ShortName().Match(message) is { Success: true } shortName ? shortName.Groups[1].Value : null;

        private static bool NamesAColumn(string message) => FullName().IsMatch(message) || AnyColumn().IsMatch(message);

        // SQLSTATE 22: data exception. The others are a function's own.
        private static bool IsAboutAValue(MySqlException ex) => ex.SqlState?.StartsWith("22", StringComparison.Ordinal) == true || ex.Number is 1301 or 1411 or 4038;

        // said: the server's words.
        private MySqlRowRefusedException Refused(string before, string said, string? hint, Exception inner)
        {
            string Whole(string words) => before + (hint is null ? words : Followed(words, hint));
            // Only a row that was sent: a trigger can say anything (SIGNAL).
            long? row = AtRow().Match(said) is { Success: true } at && long.Parse(at.Groups[1].ValueSpan, CultureInfo.InvariantCulture) is var number && number >= 1 && number <= _rows ? number : null;
            return row is null
                ? new MySqlRowRefusedException(Whole(said), inner, null, null, Whole(said))
                : new MySqlRowRefusedException(Whole(InRow(said, Written)), inner, Written + row, ColumnNamed(said), Whole(AtRow().Replace(said, "").TrimEnd()));
        }

        private static string Followed(string message, string hint) => (message.EndsWith('.') ? message : message + ".") + " " + hint;

        private const string MayBeComputed = "It names no column; a generated column or a default of the target may be the cause.";

        [GeneratedRegex(@"\bfor column '([^'`]+)' at row \d{1,9}\z", RegexOptions.CultureInvariant)]
        private static partial Regex ShortName();

        [GeneratedRegex(@"\bfor column `([^'`]+)`\.`([^'`]+)`\.`([^'`]+)` at row \d{1,9}\z", RegexOptions.CultureInvariant)]
        private static partial Regex FullName();

        [GeneratedRegex(@"\bfor column .+ at row \d{1,9}\z", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
        private static partial Regex AnyColumn();

        // "at row 3" counts the statement's rows. The user knows no statements, only the table's rows, in the order they are read.
        internal static string InRow(string message, long before)
            => AtRow().Replace(message, match => string.Create(CultureInfo.InvariantCulture, $"at row {before + long.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture)}"));

        [GeneratedRegex(@"\bat row (\d{1,9})\z", RegexOptions.CultureInvariant)]
        private static partial Regex AtRow();
    }
}
