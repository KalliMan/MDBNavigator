using MDBNavigator.Providers.Abstractions;
using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;
using System.Globalization;

namespace MDBNavigator.Providers.Oracle
{
    // Takes the rows of OracleTableCopySql.Select in pieces of about one statement of the writer. Values stay in the driver's own types, which hold everything that
    // the columns do (spec, decision 14).
    internal sealed class OracleCopyReader
    {
        // How much of a CLOB, BLOB or JSON comes with its row; the rest costs round trips of its own.
        internal const int LobPrefetch = 32 * 1024;
        internal const int FetchBytes = 1024 * 1024;

        private readonly IReadOnlyList<OracleCopyWrite> _writes;
        private readonly OracleSession _source;
        private long _row;

        internal OracleCopyReader(OracleCopyPlan plan, OracleSession source)
        {
            _writes = plan.Writes;
            _source = source;
        }

        // The highest number for the target's identity column, or the lowest one when it counts down; null for none.
        internal OracleDecimal? Furthest { get; private set; }

        // IsLast: there are no more rows.
        internal (List<object?[]> Rows, bool IsLast) Next(OracleRunningStatement running, OracleDataReader reader, OracleIdentity? identity)
        {
            var rows = new List<object?[]>();
            for (long bytes = 0; rows.Count < OracleRowWriter.MaxRows && bytes < OracleRowWriter.MaxBytes;)
            {
                if (running.IsStopping || !reader.Read())
                {
                    return (rows, true);
                }
                _row++;
                rows.Add(ReadRow(reader, out var size));
                bytes += size;
                if (identity is not null && rows[^1][identity.Place] is OracleDecimal number)
                {
                    Furthest = Further(Furthest, number, identity.CountsDown);
                }
            }
            return (rows, false);
        }

        internal static OracleDecimal Further(OracleDecimal? soFar, OracleDecimal number, bool countsDown)
            => soFar is { } other && (countsDown ? other <= number : other >= number) ? other : number;

        private object?[] ReadRow(OracleDataReader reader, out long size)
        {
            var values = new object?[_writes.Count];
            size = 0;
            var at = 0;
            // A zone takes a second column.
            for (var i = 0; i < values.Length; i++, at++)
            {
                var write = _writes[i];
                var column = at;
                if (write.Source.Form == OracleCopyForm.TimestampTz)
                {
                    at++;
                }
                if (reader.IsDBNull(column))
                {
                    if (write.RefusesNull)
                    {
                        throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                            $"Row {_row} of the source has a NULL in {write.Source.Written}, for which the target's column {write.Target.Written} would take its default (DEFAULT ON NULL)."));
                    }
                    continue;
                }
                values[i] = Read(reader, column, write, ref size);
            }
            CheckTexts(reader, values, at);
            return values;
        }

        private void CheckTexts(OracleDataReader reader, object?[] values, int firstHash)
        {
            var hash = firstHash;
            for (var i = 0; i < values.Length; i++)
            {
                var write = _writes[i];
                if (write.Source.Form != OracleCopyForm.Text)
                {
                    continue;
                }
                // Not those of a set without Unicode, which have no hash.
                var isHashed = OracleTableCopySql.IsHashed(write.Source, _source);
                var stored = isHashed && !reader.IsDBNull(hash) ? reader.GetOracleBinary(hash).Value : null;
                hash += isHashed ? 1 : 0;
                if (!OracleTableCopySql.IsAsStored((string?)values[i], stored, write.Source.Edit.IsNational, _source))
                {
                    throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                        $"Row {_row} of the source has a text in {write.Source.Written} that can't be read as it is stored: it has bytes that are no characters of the server's character set ({_source.Charset}), or it is hidden from this user."));
                }
            }
        }

        private object Read(OracleDataReader reader, int i, OracleCopyWrite write, ref long size)
        {
            switch (write.Source.Form)
            {
                case OracleCopyForm.Number:
                    var number = reader.GetOracleDecimal(i);
                    size += 22;
                    return write.MaxScale is { } scale && OracleDecimal.Round(number, scale) != number
                        ? throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                            $"Row {_row} of the source has a number in {write.Source.Written} with more decimal places than the target's column {write.Target.Written} keeps, so it would be rounded. Nothing was copied."))
                        : number;
                case OracleCopyForm.BinaryFloat:
                    size += 4;
                    return reader.GetFloat(i);
                case OracleCopyForm.BinaryDouble:
                    size += 8;
                    return reader.GetDouble(i);
                case OracleCopyForm.Boolean:
                    size += 1;
                    return reader.GetBoolean(i);
                case OracleCopyForm.Text:
                    return Sized(reader.GetOracleString(i).Value, ref size);
                case OracleCopyForm.Long:
                    var text = Sized(reader.GetOracleString(i).Value, ref size);
                    CheckSize(size);
                    return text;
                case OracleCopyForm.LargeText:
                    using (var clob = reader.GetOracleClob(i))
                    {
                        CheckSize(size += clob.Length);
                        return clob.Length == 0 ? "" : clob.Value;
                    }
                case OracleCopyForm.LargeBinary or OracleCopyForm.Json:
                    using (var blob = reader.GetOracleBlob(i))
                    {
                        CheckSize(size += blob.Length);
                        return blob.Length == 0 ? Array.Empty<byte>() : blob.Value;
                    }
                case OracleCopyForm.Raw or OracleCopyForm.LongRaw:
                    var bytes = reader.GetOracleBinary(i).Value;
                    CheckSize(size += bytes.Length);
                    return bytes;
                case OracleCopyForm.TimestampTz:
                    size += 40;
                    try
                    {
                        return new OracleZoned(reader.GetOracleTimeStamp(i), reader.GetString(i + 1));
                    }
                    // Of a moment that is in the year 10000 in UTC the driver can't make a value.
                    catch (Exception ex) when (ex is ArithmeticException or ArgumentException)
                    {
                        throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                            $"Row {_row} of the source has a moment in {write.Source.Written} that is outside the calendar in UTC, which Oracle's driver can't read."), ex);
                    }
                default:
                    size += 12;
                    return reader.GetOracleValue(i);
            }
        }

        private static string Sized(string text, ref long size)
        {
            size += 2L * text.Length;
            return text;
        }

        private void CheckSize(long size)
        {
            if (size > OracleTableCopySql.MaxRowBytes)
            {
                throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                    $"Row {_row} of the source is too long: a copy takes at most {OracleTableCopySql.MaxRowBytes / 1024 / 1024} MB in a row, counting two bytes for each character."));
            }
        }
    }
}
