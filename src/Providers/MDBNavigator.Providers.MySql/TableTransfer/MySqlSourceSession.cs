using MySqlConnector;
using System.Data;
using System.Globalization;

namespace MDBNavigator.Providers.MySql
{
    // The session of a source while its table is read: a read-only transaction, and settings that let a copy take its time. Afterwards
    // the session has the settings it had.
    internal sealed class MySqlSourceSession
    {
        private readonly MySqlClient _client;
        private string _restoreSql = "";

        public MySqlSourceSession(MySqlClient client) => _client = client;

        // As the session had it, without the word that fills up a char.
        public string SqlMode { get; private set; } = "";

        // The transaction has no snapshot yet: InnoDB takes it with the first SELECT that reads rows.
        public async Task BeginAsync(MySqlSourceStop stop)
        {
            var settings = Settings(_client.Server.IsMariaDb);
            // Read first, so that whatever fails later can be put back.
            var before = new List<string>();
            await using (var command = Command("SELECT " + string.Join(", ", settings.Select(setting => "@@SESSION." + setting.Name))))
            await using (var reader = await stop.WaitAsync(command.ExecuteReaderAsync(stop.Token)))
            {
                await stop.WaitAsync(reader.ReadAsync(stop.Token));
                for (var i = 0; i < settings.Count; i++)
                {
                    before.Add($"{settings[i].Name} = {Literal(reader.GetValue(i))}");
                    if (settings[i].Name == "sql_mode")
                    {
                        SqlMode = MySqlTableCopySql.RowSqlMode(reader.GetString(i));
                    }
                }
            }
            _restoreSql = "SET SESSION " + string.Join(", ", before);
            // REPEATABLE READ holds for the next transaction only, so there is nothing to put back. Without it, a server whose default is
            // READ UNCOMMITTED would give rows that nobody has saved yet, and with SERIALIZABLE whoever writes would wait for the copy.
            await ExecuteAsync("SET SESSION " + string.Join(", ", settings.Where(setting => setting.Value is not null).Select(setting => $"{setting.Name} = {setting.Value}"))
                + $", sql_mode = {Literal(SqlMode)}; SET TRANSACTION ISOLATION LEVEL REPEATABLE READ; START TRANSACTION READ ONLY", stop);
        }

        // Value: null when it is set later or by itself.
        private static List<(string Name, string? Value)> Settings(bool isMariaDb)
        {
            var idle = MySqlTableFill.IdleSeconds.ToString(CultureInfo.InvariantCulture);
            List<(string, string?)> settings =
            [
                ("sql_mode", null),
                ("character_set_results", null),
                // The source waits while the target makes the table (wait_timeout) and writes (net_write_timeout).
                ("wait_timeout", idle),
                ("net_write_timeout", idle)
            ];
            settings.AddRange(isMariaDb
                ?
                [
                    ("max_statement_time", "0"),
                    ("idle_transaction_timeout", "0"),
                    ("idle_readonly_transaction_timeout", "0"),
                    // Off, the names in SHOW CREATE TABLE have no quotes.
                    ("sql_quote_show_create", "1")
                ]
                : [("max_execution_time", "0")]);
            return settings;
        }

        // At once, and not when the pool resets the connection: nobody can alter the table before, and the snapshot keeps old rows alive.
        // Never throws: what went wrong first is what the user learns.
        public async Task EndAsync()
        {
            if (_client.Connection.State != ConnectionState.Open)
            {
                return;
            }
            try
            {
                await using var command = Command("ROLLBACK" + (_restoreSql.Length == 0 ? "" : "; " + _restoreSql));
                // Not the 30 seconds of the others, for a server that has gone silent.
                command.CommandTimeout = 5;
                await command.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch (Exception)
            {
                // Also when a statement that didn't end in time still has the connection, which the client closes after it.
                await MySqlConnection.ClearPoolAsync(_client.Connection);
            }
        }

        // With the connection's time limit, like every statement but the one for the rows.
        public MySqlCommand Command(string sql) => new(sql, _client.Connection);

        public async Task ExecuteAsync(string sql, MySqlSourceStop stop)
        {
            await using var command = Command(sql);
            await stop.WaitAsync(command.ExecuteNonQueryAsync(stop.Token));
        }

        private static string Literal(object value) => value switch
        {
            DBNull => "NULL",
            string text => "'" + text.Replace("'", "''") + "'",
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)!
        };
    }
}
