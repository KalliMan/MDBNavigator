using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableImport;
using MDBNavigator.Providers.MySql;
using MySqlConnector;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Text;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // A MySQL or MariaDB server for the tests of the table copy and the CSV import, which call the provider directly. What they did is always read by a
    // connection of its own, value by value as the server's bytes: the code here knows nothing of the provider's.
    internal sealed record MySqlCopyServer(string Host, int Port, bool IsMariaDb)
    {
        // How the copy tests' result reads: completed, refused or failed, or ended with something that stayed.
        internal sealed record Outcome(TableCopyResult? Result, Exception? Error, IReadOnlyList<long> Progress, TableCopyStarted? Started)
        {
            public TableCopyResult Completed => Result ?? throw new Xunit.Sdk.XunitException($"The copy failed: {Error}");
            // Nothing was written; the UI adds these words.
            public string Refusal => Error is InvalidScriptException or DbException or DatabaseObjectNotFoundException ? Error.Message
                : throw new Xunit.Sdk.XunitException($"Not the expected kind of outcome: {Error?.ToString() ?? "completed"}");
            public string Kept => Error is ChangesKeptException ? Error.Message
                : throw new Xunit.Sdk.XunitException($"Not the expected kind of outcome: {Error?.ToString() ?? "completed"}");
        }

        internal sealed record Place(MySqlCopyServer Server, string Database, string Table)
        {
            public string User { get; init; } = MySqlServerFixture.RootUser;
            public string Password { get; init; } = MySqlServerFixture.RootPassword;
            // A proxy's.
            public int? Port { get; init; }
            // Without TLS, which the app uses when the server has it: the proxy has to read the statements.
            public bool IsPlain { get; init; }
        }

        public MySqlConnection Root(string database = "") => new(new MySqlConnectionStringBuilder
        {
            Server = Host, Port = (uint)Port, UserID = MySqlServerFixture.RootUser, Password = MySqlServerFixture.RootPassword, Database = database,
            Pooling = false, AllowUserVariables = true, AllowZeroDateTime = true, TreatTinyAsBoolean = false, GuidFormat = MySqlGuidFormat.None, DefaultCommandTimeout = 300
        }.ConnectionString);

        // In UTC, so that a script's times are the same whatever zone a test gives the server.
        public async Task ExecAsync(string database, string sql)
        {
            await using var connection = Root(database);
            await connection.OpenAsync();
            await using var command = new MySqlCommand("SET time_zone = '+00:00';\n" + sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        // Each row as one text; NULL as "<null>".
        public async Task<List<string>> RowsAsync(string database, string sql)
        {
            await using var connection = Root(database);
            await connection.OpenAsync();
            // And whatever a test sets for the whole server, this reads everything.
            await using (var session = new MySqlCommand("SET SESSION sql_mode = '', time_zone = '+00:00', sql_select_limit = 18446744073709551615, sql_quote_show_create = 1", connection))
            {
                await session.ExecuteNonQueryAsync();
            }
            await using var command = new MySqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync())
            {
                rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "<null>" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
            }
            return rows;
        }

        public async Task<string> TextAsync(string database, string sql) => (await RowsAsync(database, sql)).Single();

        // Without the server's name for the table and the next number, which InnoDB moves in steps of its own.
        public async Task<string> DefinitionAsync(string database, string table) => (await RowsAsync(database, $"SHOW CREATE TABLE {Quote(table)}")).Single().Split('|', 2)[1];

        public static string Quote(string name) => "`" + name.Replace("`", "``") + "`";

        // Every value as the server's own bytes, or for a number, a date and a bit in the server's words, sorted. asText: texts as UTF-8,
        // to compare two tables with different character sets.
        public async Task<List<string>> ContentAsync(string database, string table, bool asText = false, IReadOnlyList<string>? only = null)
        {
            var columns = await RowsAsync(database, $"""
                SELECT CONCAT(DATA_TYPE, '|', COLUMN_NAME) FROM information_schema.COLUMNS
                WHERE TABLE_SCHEMA = '{database}' AND TABLE_NAME = '{table.Replace("\\", "\\\\").Replace("'", "''")}' AND COALESCE(GENERATION_EXPRESSION, '') NOT LIKE 'ROW %' ORDER BY ORDINAL_POSITION
                """);
            var values = columns.Select(column => column.Split('|', 2)).Where(column => only is null || only.Contains(column[1], StringComparer.OrdinalIgnoreCase)).Select(column =>
            {
                var name = Quote(column[1]);
                return column[0] switch
                {
                    // As .NET writes it, because the two servers write the same double differently.
                    "float" or "double" => $"CAST({name} AS DOUBLE)",
                    "bit" or "set" or "enum" => $"CONCAT(CAST({name} AS UNSIGNED), '=', HEX({name}))",
                    "char" or "varchar" or "tinytext" or "text" or "mediumtext" or "longtext" or "json" when asText => $"HEX(CONVERT({name} USING utf8mb4))",
                    "json" => $"HEX(CAST({name} AS CHAR))",
                    _ => $"HEX({(column[0] is "tinyint" or "smallint" or "mediumint" or "int" or "bigint" or "decimal" or "year" or "date" or "datetime" or "timestamp" or "time" or "uuid" or "inet4" or "inet6" ? $"CAST({name} AS CHAR)" : name)})"
                };
            }).ToList();
            return values.Count == 0 ? [] : [.. (await RowsAsync(database, $"SELECT {string.Join(", ", values)} FROM {Quote(table)}")).Order(StringComparer.Ordinal)];
        }

        // A whole database: every table's definition and rows, and the other objects. Without one table.
        public async Task<string> StateAsync(string database, string? except = null)
        {
            var text = new StringBuilder();
            foreach (var row in await RowsAsync(database, $"SELECT CONCAT(TABLE_TYPE, '|', TABLE_NAME) FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{database}' ORDER BY TABLE_NAME"))
            {
                var name = row.Split('|', 2)[1];
                if (name == except)
                {
                    continue;
                }
                text.AppendLine(row);
                if (row.StartsWith("BASE", StringComparison.Ordinal))
                {
                    text.AppendLine(await DefinitionAsync(database, name)).AppendJoin('\n', await ContentAsync(database, name)).AppendLine();
                }
            }
            return text.AppendJoin('\n', await RowsAsync(database, $"SELECT TRIGGER_NAME FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = '{database}'")).ToString();
        }

        private async Task<IDatabaseClient> ConnectAsync(Place place)
        {
            if (place.IsPlain)
            {
                var dataSource = new MySqlDataSourceBuilder(new MySqlConnectionStringBuilder
                {
                    Server = "127.0.0.1", Port = (uint)(place.Port ?? Port), UserID = place.User, Password = place.Password, Database = place.Database, SslMode = MySqlSslMode.None,
                    AllowPublicKeyRetrieval = true, AllowUserVariables = true, AllowZeroDateTime = true, TreatTinyAsBoolean = false, GuidFormat = MySqlGuidFormat.None
                }.ConnectionString).Build();
                return new MySqlClient(await dataSource.OpenConnectionAsync(), dataSource);
            }
            return await new MySqlProvider().ConnectAsync(new ConnectionSettings
            {
                ServerType = ServerType.MySQL, ServerName = Host, Port = place.Port ?? Port, UserName = place.User, Password = place.Password, DatabaseName = place.Database
            }, [IPAddress.Loopback], place.Database);
        }

        // Copies, and compares both databases before and after: nothing but the target table may ever differ, and after a copy that
        // didn't complete not even that. onStarted runs when the plan is made, before the first row.
        public static async Task<Outcome> CopyAsync(Place from, Place to, TableCopyMode mode = TableCopyMode.Create, Func<Task>? onStarted = null, Func<long, Task>? onProgress = null,
            CancellationToken ct = default, Action? onConnected = null, bool compares = true)
        {
            var same = from.Server == to.Server && from.Database == to.Database;
            var sourceBefore = compares ? await from.Server.StateAsync(from.Database, same ? to.Table : null) : "";
            var targetBefore = compares ? await to.Server.StateAsync(to.Database) : "";
            var othersBefore = compares ? await to.Server.StateAsync(to.Database, to.Table) : "";

            var progress = new ConcurrentQueue<long>();
            TableCopyStarted? startedWith = null;
            Outcome outcome;
            await using (var target = await to.Server.ConnectAsync(to))
            await using (var source = await from.Server.ConnectAsync(from))
            {
                onConnected?.Invoke();
                try
                {
                    var result = await target.TableCopy.CopyFrom(source,
                        new TableCopySpec { SourceSchema = from.Database, SourceTable = from.Table, TargetSchema = to.Database, TargetTable = to.Table, Mode = mode },
                        async started =>
                        {
                            startedWith = started;
                            await (onStarted?.Invoke() ?? Task.CompletedTask);
                        },
                        async rows =>
                        {
                            progress.Enqueue(rows);
                            await (onProgress?.Invoke(rows) ?? Task.CompletedTask);
                        }, ct);
                    outcome = new Outcome(result, null, [.. progress], startedWith);
                }
                catch (Exception ex)
                {
                    outcome = new Outcome(null, ex, [.. progress], startedWith);
                }
            }
            if (compares)
            {
                Assert.Equal(sourceBefore, await from.Server.StateAsync(from.Database, same ? to.Table : null));
                if (outcome.Error is null)
                {
                    Assert.Equal(othersBefore, await to.Server.StateAsync(to.Database, to.Table));
                }
                else if (outcome.Error is not ChangesKeptException)
                {
                    Assert.Equal(targetBefore, await to.Server.StateAsync(to.Database));
                }
            }
            return outcome;
        }

        // Imports, and compares the database before and after: nothing but the table may ever differ, and after an import that failed
        // not even that. Returns the rows, or why not.
        public async Task<(long Rows, Exception? Error)> ImportAsync(Place to, TableImportMode mode, IReadOnlyList<ImportColumn> columns, IAsyncEnumerable<string?[]> rows, CancellationToken ct = default,
            Action? onConnected = null, bool compares = true)
        {
            var before = compares ? await StateAsync(to.Database) : "";
            var others = compares ? await StateAsync(to.Database, to.Table) : "";
            long count = 0;
            Exception? error = null;
            await using (var client = await ConnectAsync(to))
            {
                onConnected?.Invoke();
                try
                {
                    count = await client.TableImport.Import(new TableImportSpec { Schema = to.Database, Table = to.Table, Mode = mode, Columns = columns }, rows, ct);
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            }
            if (compares)
            {
                Assert.Equal(others, await StateAsync(to.Database, to.Table));
                if (error is not null)
                {
                    Assert.Equal(before, await StateAsync(to.Database));
                }
            }
            return (count, error);
        }

        // A script of the app's, run as another tool would.
        public async Task RunScriptAsync(string database, string script)
        {
            await using var connection = Root(database);
            await connection.OpenAsync();
            await using var command = new MySqlCommand(script, connection);
            await command.ExecuteNonQueryAsync();
        }

        public async Task<IAsyncDisposable> WithGlobalAsync(string variable, string value)
        {
            var before = await TextAsync("", $"SELECT @@GLOBAL.{variable}");
            await SetAsync(value);
            return new Restore(() => SetAsync(before));
            Task SetAsync(string text) => ExecAsync("", $"SET GLOBAL {variable} = {(text.All(char.IsAsciiDigit) && text != "" ? text : "'" + text + "'")}");
        }

        private sealed class Restore(Func<Task> undo) : IAsyncDisposable
        {
            public async ValueTask DisposeAsync() => await undo();
        }
    }
}
