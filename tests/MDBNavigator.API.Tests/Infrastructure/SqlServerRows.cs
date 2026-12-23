using MDBNavigator.Providers.Abstractions.TableTransfer;
using Microsoft.Data.SqlClient;
using System.Globalization;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // What really is in a SQL Server table, for the tests of a copy from another database type.
    public static class SqlServerRows
    {
        // The rows in shared texts, by what each column really is, ordered by the first column. table: quoted. The connection is open.
        public static async Task<List<string?[]>> ReadAsync(SqlConnection connection, string table)
        {
            await using var command = new SqlCommand($"SELECT * FROM {table} ORDER BY 1", connection) { CommandTimeout = 300 };
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string?[]>();
            while (await reader.ReadAsync())
            {
                rows.Add([.. Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? null : reader.GetDataTypeName(i) switch
                {
                    "bit" => SharedValue.FromBoolean(reader.GetBoolean(i)),
                    "tinyint" or "smallint" or "int" or "bigint" => SharedValue.FromInteger(Convert.ToInt64(reader.GetValue(i), CultureInfo.InvariantCulture)),
                    "decimal" => Shared(SharedType.Decimal(), reader.GetSqlDecimal(i).ToString()),
                    "money" or "smallmoney" => Shared(SharedType.Decimal(), reader.GetDecimal(i).ToString(CultureInfo.InvariantCulture)),
                    "real" => SharedValue.FromSingle(reader.GetFloat(i)),
                    "float" => SharedValue.FromDouble(reader.GetDouble(i)),
                    "varbinary" or "binary" or "timestamp" => SharedValue.FromBytes((byte[])reader.GetValue(i)),
                    "date" => SharedValue.FromDate(reader.GetFieldValue<DateOnly>(i)),
                    "time" => SharedValue.FromTime(TimeOnly.FromTimeSpan(reader.GetTimeSpan(i))),
                    "datetime2" or "datetime" or "smalldatetime" => SharedValue.FromDateTime(reader.GetDateTime(i)),
                    "datetimeoffset" => SharedValue.FromInstant(reader.GetDateTimeOffset(i)),
                    "uniqueidentifier" => SharedValue.FromUuid(reader.GetGuid(i)),
                    _ => reader.GetString(i)
                })]);
            }
            return rows;

            static string Shared(SharedType type, string text) => SharedValue.Read(type, text).Text!;
        }
    }
}
