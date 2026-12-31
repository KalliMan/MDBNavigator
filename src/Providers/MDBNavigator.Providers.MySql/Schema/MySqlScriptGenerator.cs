using Dapper;
using MDBNavigator.Providers.Abstractions;
using MySqlConnector;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // Scripts for the tree's menu. The templates are here; the definitions are the server's own (SHOW CREATE), made runnable by
    // MySqlDefinitionScript.
    // Names have no database in front, so a script works in the database of the tab it is opened in. The request's schema is
    // that database (the two are the same in MySQL); InDatabase refuses any other, which no script could name.
    internal sealed class MySqlScriptGenerator : IDatabaseScriptGenerator
    {
        private readonly MySqlConnection _connection;
        private readonly MySqlServerInfo _server;

        public MySqlScriptGenerator(MySqlConnection connection, MySqlServerInfo server)
        {
            _connection = connection;
            _server = server;
        }

        public string GetTopNTableRecordsScript(string schema, string table, int? recordsNumber)
            => $"SELECT * FROM {InDatabase(schema, table)}{(recordsNumber is > -1 ? $" LIMIT {recordsNumber}" : "")};";

        public string GetCreateNewTableScript(string schema)
        {
            InDatabase(schema);
            return """
                CREATE TABLE `MyTable`
                (
                    `Id` int NOT NULL AUTO_INCREMENT,
                    PRIMARY KEY (`Id`)
                );
                """.ReplaceLineEndings("\n");
        }

        public string GetDropTableScript(string schema, string table) => $"DROP TABLE {InDatabase(schema, table)};";

        public string GetDropViewScript(string schema, string name) => $"DROP VIEW {InDatabase(schema, name)};";

        // The templates run as they are on both servers. Plain CREATE: MySQL has no CREATE OR REPLACE PROCEDURE.
        public string GetCreateStoredProcedureScript(string schema)
        {
            InDatabase(schema);
            return """
                DELIMITER $$
                CREATE PROCEDURE `MyProcName`(IN p_id int, OUT p_status varchar(255))
                BEGIN
                    DECLARE v_now datetime DEFAULT NOW();

                    SELECT p_id AS `Id`, v_now AS `Now`;
                    SET p_status = 'SUCCESS';
                END$$
                DELIMITER ;

                """.ReplaceLineEndings("\n");
        }

        // With its binary log on, MySQL's default, the server takes a function only with DETERMINISTIC, NO SQL or READS SQL DATA.
        public string GetCreateFunctionScript(string schema)
        {
            InDatabase(schema);
            return """
                DELIMITER $$
                CREATE FUNCTION `MyFuncName`(p_id int) RETURNS varchar(255)
                DETERMINISTIC NO SQL
                BEGIN
                    DECLARE v_status varchar(255);

                    SET v_status = CONCAT('SUCCESS ', p_id);
                    RETURN v_status;
                END$$
                DELIMITER ;

                """.ReplaceLineEndings("\n");
        }

        public string GetCreateViewScript(string schema)
        {
            InDatabase(schema);
            return """
                CREATE OR REPLACE VIEW `MyView` AS
                SELECT 1 AS `Id`, 'your query here' AS `Name`;
                """.ReplaceLineEndings("\n");
        }

        public async Task<string> GetCreateTableScript(string schema, string table, CancellationToken ct = default)
            => await DefinitionScript(
                await ReadDefinition(MySqlObjectKind.Table, schema, table, ct) ?? throw new DatabaseObjectNotFoundException($"Table {schema}.{table} was not found."), ct);

        public async Task<string> GetViewDefinition(string schema, string name, CancellationToken ct = default)
            => await DefinitionScript(
                await ReadDefinition(MySqlObjectKind.View, schema, name, ct) ?? throw new DatabaseObjectNotFoundException($"View {schema}.{name} was not found."), ct);

        public async Task<string> GetProcedureDefinition(string schema, string name, CancellationToken ct = default)
            => MySqlDefinitionScript.Build(await ReadRoutines(schema, name, ct), await ReadSession(ct));

        public async Task<string> GetDropProcedureScript(string schema, string name, CancellationToken ct = default)
        {
            var routines = await ReadRoutines(schema, name, ct);
            return (routines.Count > 1 ? MySqlDefinitionScript.BothKinds(name) : "")
                + string.Join("\n", routines.Select(routine => $"DROP {(routine.Kind == MySqlObjectKind.Procedure ? "PROCEDURE" : "FUNCTION")} {Quote(name)};"));
        }

        // The database scripts. Unlike the others, they are about a database that the tab is not in, so the names have it in front.
        public string GetCreateDatabaseScript() => "CREATE DATABASE `MyDatabase`;";

        public string GetDropDatabaseScript(string name)
            => "-- This deletes the database with everything in it, and can't be undone.\n"
                + $"DROP DATABASE {QuoteInput(name, nameof(name))};";

        // Neither server can rename a database: the script makes a new one and moves the tables. What can't be moved is said in
        // comments, and dropping the old database is left to the user.
        public async Task<string> GetRenameDatabaseScript(string name, CancellationToken ct = default)
        {
            var database = QuoteInput(name, nameof(name));
            var renamed = Quote(name + "_new");
            var server = _server.IsMariaDb ? "MariaDB" : "MySQL";

            var tables = new List<string>();
            var views = new List<string>();
            var withTriggers = new List<string>();
            string create;
            try
            {
                create = await CreateDatabaseStatement(database, renamed, ct);
                await using (var command = new MySqlCommand($"SHOW FULL TABLES FROM {database}", _connection))
                await using (var reader = await command.ExecuteReaderAsync(ct))
                {
                    while (await reader.ReadAsync(ct))
                    {
                        (reader.GetString(1) is "VIEW" or "SYSTEM VIEW" ? views : tables).Add(reader.GetString(0));
                    }
                }
                await using (var command = new MySqlCommand($"SHOW TRIGGERS FROM {database}", _connection))
                await using (var reader = await command.ExecuteReaderAsync(ct))
                {
                    var tableColumn = reader.GetOrdinal("Table");
                    while (await reader.ReadAsync(ct))
                    {
                        withTriggers.Add(reader.GetString(tableColumn));
                    }
                }
            }
            catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.UnknownDatabase)
            {
                throw new DatabaseObjectNotFoundException($"Database {name} was not found.");
            }

            var lines = new List<string>
            {
                $"-- {server} can't rename a database. This makes a new one and moves the tables into it.",
                "-- Not moved: views, procedures, functions, events and permissions. Make them again in the new database."
            };
            if (views.Count > 0)
            {
                lines.Add(InComment($"-- Views in this database: {NameList(views)}."));
            }
            if (withTriggers.Count > 0)
            {
                // These tables stay in the RENAME TABLE: it then fails as a whole, which is better than moving half a database.
                var names = NameList(withTriggers.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList());
                lines.Add(InComment($"-- Tables with triggers, which {server} moves only without them (drop the triggers first, and make them again afterwards): {names}."));
            }
            lines.Add(create);
            if (tables.Count > 0)
            {
                lines.Add("RENAME TABLE");
                lines.Add(string.Join(",\n", tables.Select(table => $"    {database}.{Quote(table)} TO {renamed}.{Quote(table)}")) + ";");
            }
            lines.Add("-- When everything is in the new database:");
            lines.Add(InComment($"-- DROP DATABASE {database};"));
            return string.Join('\n', lines);
        }

        // SHOW CREATE DATABASE keeps the character set and collation. Where its text doesn't begin as expected (ANSI_QUOTES,
        // sql_quote_show_create = 0), a plain statement is safer than replacing a name somewhere in it.
        private async Task<string> CreateDatabaseStatement(string database, string renamed, CancellationToken ct)
        {
            await using var command = new MySqlCommand($"SHOW CREATE DATABASE {database}", _connection);
            await using var reader = await command.ExecuteReaderAsync(ct);
            var beginning = $"CREATE DATABASE {database}";
            return await reader.ReadAsync(ct) && reader.GetString(1) is var text && text.StartsWith(beginning, StringComparison.Ordinal)
                ? $"CREATE DATABASE {renamed}{text[beginning.Length..]};"
                : $"CREATE DATABASE {renamed};";
        }

        // A long list would hide the script under it.
        private static string NameList(IReadOnlyList<string> names)
        {
            const int Shown = 20;
            var list = string.Join(", ", names.Take(Shown).Select(Quote));
            return names.Count > Shown ? $"{list} and {names.Count - Shown} more" : list;
        }

        // DEFAULT also stands for the next number of an auto-increment column. What the server computes takes no value at all:
        // generated columns, and the start and end of a row in MariaDB's tables with history. SHOW COLUMNS lists only the columns
        // this user has a right on.
        public async Task<string> GetInsertTableScript(string schema, string table, CancellationToken ct = default)
        {
            var name = InDatabase(schema, table);
            List<ColumnRow> columns;
            try
            {
                columns = (await _connection.QueryAsync<ColumnRow>(MySqlCommands.Command($"SHOW COLUMNS FROM {name}", ct: ct))).AsList();
            }
            catch (MySqlException ex) when (ex.ErrorCode is MySqlErrorCode.NoSuchTable or MySqlErrorCode.UnknownTable)
            {
                throw new DatabaseObjectNotFoundException($"Table {schema}.{table} was not found.");
            }
            return InsertScript(name, columns.Where(column => !IsComputed(column.Extra)).Select(column => Quote(column.Field)).ToList());
        }

        // Without a column, () VALUES () is the whole insert.
        internal static string InsertScript(string table, IReadOnlyCollection<string> columns)
            => columns.Count == 0
                ? $"INSERT INTO {table} () VALUES ();"
                : $"INSERT INTO {table} ({string.Join(", ", columns)})\nVALUES ({string.Join(", ", columns.Select(_ => "DEFAULT"))});";

        // Not MySQL's DEFAULT_GENERATED, which only says that the default is an expression.
        internal static bool IsComputed(string extra)
            => extra.Contains("VIRTUAL GENERATED", StringComparison.Ordinal) || extra.Contains("STORED GENERATED", StringComparison.Ordinal);

        private sealed class ColumnRow
        {
            public string Field { get; init; } = "";
            public string Extra { get; init; } = "";
        }

        private string InDatabase(string schema, string name)
        {
            InDatabase(schema);
            return QuoteInput(name, nameof(name));
        }

        // Ignoring case: with lower_case_table_names 1 or 2 the server's lists and the connection may spell it differently.
        private void InDatabase(string schema)
        {
            QuoteInput(schema, nameof(schema));
            if (!string.Equals(schema, _connection.Database, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("For MySQL and MariaDB the schema is the database: the two must be the same.", nameof(schema));
            }
        }

        // The tree uses one endpoint for both kinds, and both can have the same name.
        private async Task<IReadOnlyList<MySqlDefinition>> ReadRoutines(string schema, string name, CancellationToken ct)
        {
            var routines = new List<MySqlDefinition>();
            foreach (var kind in new[] { MySqlObjectKind.Procedure, MySqlObjectKind.Function })
            {
                if (await ReadDefinition(kind, schema, name, ct) is { } routine)
                {
                    routines.Add(routine);
                }
            }
            return routines.Count > 0 ? routines : throw new DatabaseObjectNotFoundException($"Routine {schema}.{name} was not found.");
        }

        private async Task<string> DefinitionScript(MySqlDefinition definition, CancellationToken ct)
            => MySqlDefinitionScript.Build([definition], await ReadSession(ct));

        internal async Task<MySqlSession> ReadSession(CancellationToken ct)
        {
            var (user, mode) = await _connection.QuerySingleAsync<(string, string)>(MySqlCommands.Command("SELECT CURRENT_USER(), @@sql_mode", ct: ct));
            return new MySqlSession(user, mode, _server.IsMariaDb);
        }

        // SHOW CREATE TABLE and SHOW CREATE VIEW leave parts out when the session's sql_mode has ANSI, ORACLE (MariaDB) or one of
        // NO_FIELD_OPTIONS, NO_TABLE_OPTIONS and NO_KEY_OPTIONS: the ALGORITHM, DEFINER and SQL SECURITY of a view, the ENGINE,
        // AUTO_INCREMENT, character set, ROW_FORMAT and COMMENT of a table, and on MariaDB even a column's AUTO_INCREMENT. A script made
        // from that would recreate a view with another owner and security. So the two run with an empty mode, and the session's own
        // goes back afterwards, also after an error: the connection stays in use. A routine's text is the one it was made with and
        // doesn't depend on the session's mode.
        // The table's triggers are listed too, so that the script can say what it leaves out.
        internal async Task<MySqlDefinition?> ReadDefinition(MySqlObjectKind kind, string schema, string name, CancellationToken ct)
        {
            var quoted = InDatabase(schema, name);
            if (kind is MySqlObjectKind.Procedure or MySqlObjectKind.Function)
            {
                return await ShowCreate(kind, name, quoted, ct);
            }

            var (sessionMode, lowerCaseTableNames) = await _connection.QuerySingleAsync<(string, int)>(
                MySqlCommands.Command("SELECT @@sql_mode, @@lower_case_table_names", ct: ct));
            MySqlDefinition? definition;
            try
            {
                await _connection.ExecuteAsync(MySqlCommands.Command("SET SESSION sql_mode = ''", ct: ct));
                definition = await ShowCreate(kind, name, quoted, ct);
            }
            catch
            {
                // What went wrong is more useful than a second failure: a broken connection has lost its mode anyway.
                try
                {
                    await RestoreMode(sessionMode);
                }
                catch (Exception ex) when (ex is MySqlException or InvalidOperationException or IOException)
                {
                }
                throw;
            }
            await RestoreMode(sessionMode);
            return kind == MySqlObjectKind.Table && definition is { Text: not null }
                ? definition with { Triggers = await ReadTriggers(name, lowerCaseTableNames, ct) }
                : definition;
        }

        // Not with the caller's token: a cancelled run must not leave the connection in the wrong mode. A mode is a list of words, but
        // the quote is doubled all the same.
        private Task RestoreMode(string mode)
            => _connection.ExecuteAsync(MySqlCommands.Command($"SET SESSION sql_mode = '{mode.Replace("'", "''")}'"));

        // SHOW TRIGGERS and not information_schema: it names the database exactly as the server does (MariaDB compares the schema
        // there ignoring accents), and the name needs no parameter (see ShowCreate). It lists the triggers of the whole database, so
        // the table is picked here, as the server compares names: by case where lower_case_table_names is not 0. The server lists
        // triggers only to a user with the TRIGGER privilege: others get none, and the script can't name any.
        private async Task<IReadOnlyList<string>> ReadTriggers(string table, int lowerCaseTableNames, CancellationToken ct)
        {
            var triggers = new List<string>();
            var comparison = lowerCaseTableNames == 0 ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            await using var command = new MySqlCommand("SHOW TRIGGERS", _connection);
            await using var reader = await command.ExecuteReaderAsync(ct);
            var triggerColumn = reader.GetOrdinal("Trigger");
            var tableColumn = reader.GetOrdinal("Table");
            while (await reader.ReadAsync(ct))
            {
                if (string.Equals(reader.GetString(tableColumn), table, comparison))
                {
                    triggers.Add(reader.GetString(triggerColumn));
                }
            }
            return triggers.Order(StringComparer.Ordinal).ToList();
        }

        // SHOW CREATE, and not information_schema: it takes the name as it is (no parameter, in which the driver doubles
        // backslashes even when the server doesn't read them so), and compares it as the server itself does.
        // Null when there is no such object. SHOW CREATE TABLE also answers for a view, with other columns.
        private async Task<MySqlDefinition?> ShowCreate(MySqlObjectKind kind, string name, string quoted, CancellationToken ct)
        {
            try
            {
                await using var command = new MySqlCommand($"SHOW CREATE {kind.ToString().ToUpperInvariant()} {quoted}", _connection);
                await using var reader = await command.ExecuteReaderAsync(ct);
                var isRoutine = kind is MySqlObjectKind.Procedure or MySqlObjectKind.Function;
                var textColumn = isRoutine ? 2 : 1;
                if (!await reader.ReadAsync(ct) || reader.GetName(textColumn) != $"Create {kind}")
                {
                    return null;
                }
                return new MySqlDefinition(kind, name,
                    await reader.IsDBNullAsync(textColumn, ct) ? null : reader.GetString(textColumn),
                    isRoutine ? reader.GetString(1) : null);
            }
            // The tree lists information_schema's views. MySQL shows the text of most, MariaDB of none.
            catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.WrongObject && kind == MySqlObjectKind.View
                && string.Equals(_connection.Database, "information_schema", StringComparison.OrdinalIgnoreCase))
            {
                return new MySqlDefinition(kind, name, null, IsServersOwn: true);
            }
            // UnknownTable: what information_schema says instead of NoSuchTable.
            catch (MySqlException ex) when (ex.ErrorCode is MySqlErrorCode.NoSuchTable or MySqlErrorCode.UnknownTable or MySqlErrorCode.StoredProcedureDoesNotExist or MySqlErrorCode.WrongObject)
            {
                return null;
            }
            catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.TableAccessDenied)
            {
                return new MySqlDefinition(kind, name, null);
            }
        }
    }
}
