using Dapper;
using MDBNavigator.Providers.Abstractions;
using MySqlConnector;
using System.Text;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // What the servers' catalogs say about a table that a copy reads, or that a copy or an import fills.
    internal static class MySqlCopyCatalog
    {
        public static Task<MySqlFillSession> SessionAsync(MySqlConnection connection, CancellationToken ct)
            => connection.QuerySingleAsync<MySqlFillSession>(Command("SELECT @@SESSION.sql_mode AS SqlMode, CAST(@@SESSION.max_allowed_packet AS SIGNED) AS MaxAllowedPacket, "
                + "@@SESSION.explicit_defaults_for_timestamp AS ExplicitTimestamps, @@lower_case_table_names AS LowerCaseNames, @@SESSION.time_zone AS TimeZone", ct));

        // As MySqlTableEditor.CatalogSql: the name as bytes, only base tables. Null when there is none.
        public static async Task<MySqlCopyTable?> ReadTableAsync(MySqlConnection connection, MySqlServerInfo server, string table, bool isSource, CancellationToken ct)
        {
            var name = "X'" + Convert.ToHexString(Encoding.UTF8.GetBytes(table)) + "'";
            var info = await connection.QuerySingleOrDefaultAsync<MySqlCopyTableRow>(Command($@"
SELECT t.ENGINE AS Engine, e.TRANSACTIONS AS Transactions, CAST(t.TABLE_ROWS AS SIGNED) AS `Rows`, t.TABLE_COLLATION AS Collation
FROM information_schema.TABLES t
LEFT JOIN information_schema.ENGINES e ON e.ENGINE = t.ENGINE
WHERE t.TABLE_SCHEMA = DATABASE() AND CAST(t.TABLE_NAME AS BINARY) = {name} AND t.TABLE_TYPE IN ('BASE TABLE', 'SYSTEM VERSIONED')", ct));
            if (info is null)
            {
                return null;
            }
            await ExecuteAsync(connection, $"SELECT 1 FROM {Quote(table)} LIMIT 0", ct);

            var text = await ShowCreateAsync(connection, table, isSource, ct);
            MySqlTableDefinition definition;
            try
            {
                definition = MySqlTableDefinition.Parse(text);
            }
            catch (FormatException ex)
            {
                throw new InvalidScriptException($"The app can't read the definition of the table {table}.", ex);
            }
            var columns = await connection.QueryAsync<MySqlEditColumnRow>(Command($@"
SELECT COLUMN_NAME AS Name, DATA_TYPE AS DataType, COLUMN_TYPE AS ColumnType, CHARACTER_SET_NAME AS CharacterSet, COLLATION_NAME AS Collation,
       IS_NULLABLE = 'YES' AS IsNullable, COLUMN_DEFAULT AS ColumnDefault, EXTRA AS Extra,
       CAST(NUMERIC_SCALE AS SIGNED) AS NumericScale, CAST(DATETIME_PRECISION AS SIGNED) AS DateTimePrecision,
       CAST(CHARACTER_MAXIMUM_LENGTH AS SIGNED) AS MaxLength, CAST(CHARACTER_OCTET_LENGTH AS SIGNED) AS OctetLength
FROM information_schema.COLUMNS
WHERE TABLE_SCHEMA = DATABASE() AND CAST(TABLE_NAME AS BINARY) = {name}
ORDER BY ORDINAL_POSITION", ct));
            // Listed only to a user with the TRIGGER privilege.
            var triggers = await connection.QueryAsync<string>(Command($@"
SELECT TRIGGER_NAME FROM information_schema.TRIGGERS
WHERE EVENT_OBJECT_SCHEMA = DATABASE() AND CAST(EVENT_OBJECT_TABLE AS BINARY) = {name} ORDER BY TRIGGER_NAME", ct));
            // Asked for the target only.
            var hidesTriggers = !server.IsMariaDb && !isSource && !await SeesTriggersAsync(connection, name, ct);
            return new MySqlCopyTable
            {
                Name = table,
                Info = info,
                Server = server,
                Definition = definition,
                Columns = MySqlTableCopySql.Columns(table, columns, definition, server.IsMariaDb),
                Triggers = triggers.ToList(),
                HidesTriggers = hidesTriggers
            };
        }

        // MySQL only. Without roles, whose privileges aren't in these lists: then the note is there although it needn't be.
        private static async Task<bool> SeesTriggersAsync(MySqlConnection connection, string name, CancellationToken ct)
        {
            // With partial_revokes (MySQL 8.0.16) a privilege on *.* can be revoked for one database, which the lists don't show:
            // then it proves nothing. SHOW, because naming a variable that a server doesn't have is an error.
            // Then _ and % in the database name of a grant are ordinary characters too, written with a backslash or without.
            var isPartlyRevocable = (await connection.QueryAsync(Command("SHOW GLOBAL VARIABLES WHERE Variable_name = 'partial_revokes' AND Value = 'ON'", ct))).Any();
            var isThisDatabase = isPartlyRevocable
                ? "CAST(REPLACE(REPLACE(TABLE_SCHEMA, X'5C5F', '_'), X'5C25', '%') AS BINARY) = CAST(DATABASE() AS BINARY)"
                : "DATABASE() LIKE TABLE_SCHEMA";
            return await connection.ExecuteScalarAsync<long>(Command($@"
SELECT (SELECT COUNT(*) FROM information_schema.USER_PRIVILEGES WHERE PRIVILEGE_TYPE = 'TRIGGER'{(isPartlyRevocable ? " AND FALSE" : "")})
     + (SELECT COUNT(*) FROM information_schema.SCHEMA_PRIVILEGES WHERE PRIVILEGE_TYPE = 'TRIGGER' AND {isThisDatabase})
     + (SELECT COUNT(*) FROM information_schema.TABLE_PRIVILEGES WHERE PRIVILEGE_TYPE = 'TRIGGER' AND TABLE_SCHEMA = DATABASE() AND CAST(TABLE_NAME AS BINARY) = {name})", ct)) > 0;
        }

        // Needs an empty sql_mode (MySqlScriptGenerator says why). The source has it; the target's own mode is put back.
        // MariaDB shows a view here too, which isn't a base table and never gets here.
        private static async Task<string> ShowCreateAsync(MySqlConnection connection, string table, bool hasEmptyMode, CancellationToken ct)
        {
            var mode = hasEmptyMode ? null : await connection.ExecuteScalarAsync<string>(Command("SELECT @@SESSION.sql_mode", ct));
            if (mode is not null)
            {
                await ExecuteAsync(connection, "SET SESSION sql_mode = ''", ct);
            }
            string text;
            await using (var command = new MySqlCommand($"SHOW CREATE TABLE {Quote(table)}", connection) { CommandTimeout = 0 })
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                await reader.ReadAsync(ct);
                text = reader.GetString(1);
            }
            if (mode is not null)
            {
                // After an error nothing but the ROLLBACK follows.
                await ExecuteAsync(connection, $"SET SESSION sql_mode = '{mode.Replace("'", "''")}'", ct);
            }
            return text;
        }

        private static async Task ExecuteAsync(MySqlConnection connection, string sql, CancellationToken ct)
        {
            await using var command = new MySqlCommand(sql, connection) { CommandTimeout = 0 };
            await command.ExecuteNonQueryAsync(ct);
        }

        private static CommandDefinition Command(string sql, CancellationToken ct) => new(sql, commandTimeout: 0, cancellationToken: ct);
    }
}
