using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using MySqlConnector;
using System.Data;
using System.Text;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // What the catalog says about a table that is copied to another database type. columns: how each of table.Columns is read.
    internal sealed record MySqlSourceDefinition(SharedTable Table, IReadOnlyList<MySqlSourceColumn> Columns)
    {
        private const int TableAccessDenied = 1142;
        private const int NoSuchTable = 1146;
        private const int LockWaitTimeout = 1205;

        // In the transaction of MySqlSourceSession.BeginAsync. Null: there is no such table.
        internal static async Task<MySqlSourceDefinition?> ReadAsync(MySqlClient client, MySqlSourceSession session, MySqlSourceStop stop, string table)
        {
            // First, and also when it is no table: a SELECT without rows holds the table's definition until the transaction ends.
            // Who wants to change, empty, rename or drop the table waits (others read and write as before), so the rows are those
            // of the table that is described here.
            if (!await HoldAsync(session, stop, client, table))
            {
                return null;
            }

            // The name as bytes: a comparison of texts would take other names for it.
            var name = "X'" + Convert.ToHexString(Encoding.UTF8.GetBytes(table)) + "'";
            var info = (await QueryAsync<MySqlSourceTableRow>(client, stop, $@"
SELECT TABLE_TYPE AS TableType, ENGINE AS Engine, CAST(TABLE_ROWS AS SIGNED) AS `Rows`
FROM information_schema.TABLES
WHERE TABLE_SCHEMA = DATABASE() AND CAST(TABLE_NAME AS BINARY) = {name} AND TABLE_TYPE IN ('BASE TABLE', 'SYSTEM VERSIONED')")).SingleOrDefault();
            if (info is null)
            {
                return null;
            }
            var rows = await QueryAsync<MySqlSourceColumnRow>(client, stop, $@"
SELECT c.COLUMN_NAME AS Name, c.DATA_TYPE AS DataType, c.COLUMN_TYPE AS ColumnType, c.CHARACTER_SET_NAME AS CharacterSet,
       c.IS_NULLABLE = 'YES' AS IsNullable, c.COLUMN_DEFAULT AS ColumnDefault, c.EXTRA AS Extra, c.PRIVILEGES AS Privileges,
       CAST(c.CHARACTER_MAXIMUM_LENGTH AS SIGNED) AS MaxLength, CAST(c.NUMERIC_PRECISION AS SIGNED) AS `Precision`,
       CAST(c.NUMERIC_SCALE AS SIGNED) AS Scale, CAST(c.DATETIME_PRECISION AS SIGNED) AS DateTimePrecision
FROM information_schema.COLUMNS c
WHERE c.TABLE_SCHEMA = DATABASE() AND CAST(c.TABLE_NAME AS BINARY) = {name}
ORDER BY c.ORDINAL_POSITION");

            var statement = await ShowCreateAsync(session, stop, table);
            var hasPeriodKey = false;
            // The names of the key's columns, in its order. Null: the definition doesn't say.
            List<string>? key = null;
            // The columns that the catalog's rows lack.
            var hidden = new List<MySqlSourceColumnRow>();
            if (statement is not null)
            {
                MySqlTableDefinition definition;
                try
                {
                    definition = MySqlTableDefinition.Parse(statement);
                }
                catch (FormatException ex)
                {
                    throw new InvalidScriptException($"The app can't read the definition of the table {table}.", ex);
                }
                // The definition has the period's name there, and not its two columns.
                hasPeriodKey = definition.PrimaryKey.Any(part => part.HasPeriod);
                key = hasPeriodKey ? null : definition.PrimaryKey.Select(part => part.Name).ToList();
                var json = definition.Columns.Where(column => column.IsJson).Select(column => column.Name).ToHashSet(StringComparer.Ordinal);
                foreach (var row in rows)
                {
                    row.IsJsonText = json.Contains(row.Name);
                }
                // A right to the table that isn't one to read it (DELETE, ALTER…) gives the login the statement, but COLUMNS still has
                // only the columns that it may read.
                hidden.AddRange(definition.Columns.Select(column => new MySqlSourceColumnRow
                {
                    Name = column.Name, DataType = column.Type.Split('(', ' ')[0], ColumnType = column.Type, IsJsonText = column.IsJson
                }));
            }
            var isKeyUnknown = false;
            if (key is null)
            {
                // MySQL names all columns of the key here, those too that it hides in COLUMNS. MariaDB names a key only to who may use each
                // of its columns, and doesn't say that it hides one. Not joined with COLUMNS: MariaDB would take Users for users there,
                // and é for e.
                key = await QueryAsync<string>(client, stop, $@"
SELECT COLUMN_NAME FROM information_schema.STATISTICS
WHERE TABLE_SCHEMA = DATABASE() AND CAST(TABLE_NAME AS BINARY) = {name} AND INDEX_NAME = 'PRIMARY'
ORDER BY SEQ_IN_INDEX");
                isKeyUnknown = client.Server.IsMariaDb && key.Count == 0;
            }
            hidden.AddRange(key.Select(column => new MySqlSourceColumnRow { Name = column, ColumnType = "unknown" }));
            var shown = rows.Select(row => row.Name).ToHashSet(StringComparer.Ordinal);
            // The login has no right to read them, so they are left out. A key with one of them is lost: the rest would be another key.
            rows.AddRange(hidden.Where(column => shown.Add(column.Name)));
            foreach (var row in rows)
            {
                row.KeyPosition = key.IndexOf(row.Name) is >= 0 and var position ? position + 1 : null;
            }

            var columns = new List<MySqlSourceColumn>();
            var leftOut = new List<LeftOutColumn>();
            foreach (var row in rows)
            {
                if (!MySqlSourceColumns.CanRead(row))
                {
                    leftOut.Add(MySqlSourceColumns.LeftOut(row, "you aren't allowed to read it"));
                }
                else if (MySqlSourceColumns.Column(row, client.Server.IsMariaDb) is { } column)
                {
                    columns.Add(column);
                }
                else
                {
                    leftOut.Add(MySqlSourceColumns.LeftOut(row, "the app doesn't know its type"));
                }
            }
            return new MySqlSourceDefinition(new SharedTable
            {
                Schema = client.Connection.Database,
                Name = table,
                Columns = columns.Select(column => column.Shared).ToList(),
                LeftOut = leftOut,
                EstimatedRows = info.Rows is > 0 and var count ? count : null,
                Remarks = MySqlSourceColumns.TableRemarks(info, rows.Any(MySqlSourceColumns.CanRead), statement is not null, isKeyUnknown, hasPeriodKey).ToList()
            }, columns);
        }

        // False: there is no such table. Without a right to any column nothing is held, and the review says so.
        private static async Task<bool> HoldAsync(MySqlSourceSession session, MySqlSourceStop stop, MySqlClient client, string table)
        {
            try
            {
                await session.ExecuteAsync($"SELECT 1 FROM {Quote(table)} LIMIT 0", stop);
                return true;
            }
            catch (MySqlException ex) when (ex.Number == NoSuchTable)
            {
                return false;
            }
            catch (MySqlException ex) when (ex.Number == TableAccessDenied)
            {
                return true;
            }
            // The connection's time limit, or a shorter one of the server for such locks. With a server that has gone silent the
            // connection isn't open any more.
            catch (MySqlException ex) when ((ex.ErrorCode == MySqlErrorCode.CommandTimeoutExpired || ex.Number == LockWaitTimeout) && client.Connection.State == ConnectionState.Open)
            {
                throw new InvalidScriptException($"Table {client.Connection.Database}.{table} is being changed right now. Try again when that is done.", ex);
            }
        }

        // Null for a login without a right to the table as a whole: it doesn't get the statement, and COLUMNS lists only what it has a
        // right to. Needs an empty sql_mode for MySqlTableDefinition. Only after HoldAsync: the servers settle parts of a virtual column in
        // the mode of the session that opens the table, and that has to be the one that the rows are read in.
        private static async Task<string?> ShowCreateAsync(MySqlSourceSession session, MySqlSourceStop stop, string table)
        {
            await session.ExecuteAsync("SET SESSION sql_mode = ''", stop);
            string? statement;
            try
            {
                await using var command = session.Command($"SHOW CREATE TABLE {Quote(table)}");
                await using var reader = await stop.WaitAsync(command.ExecuteReaderAsync(stop.Token));
                await stop.WaitAsync(reader.ReadAsync(stop.Token));
                statement = reader.GetString(1);
            }
            catch (MySqlException ex) when (ex.Number == TableAccessDenied)
            {
                statement = null;
            }
            await session.ExecuteAsync($"SET SESSION sql_mode = '{session.SqlMode.Replace("'", "''")}'", stop);
            return statement;
        }

        private static async Task<List<T>> QueryAsync<T>(MySqlClient client, MySqlSourceStop stop, string sql)
            => (await stop.WaitAsync(client.Connection.QueryAsync<T>(new CommandDefinition(sql, cancellationToken: stop.Token)))).AsList();
    }
}
