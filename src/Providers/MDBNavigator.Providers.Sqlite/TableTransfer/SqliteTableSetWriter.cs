using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using Microsoft.Data.Sqlite;

namespace MDBNavigator.Providers.Sqlite
{
    // The foreign keys of tables that a copy fills, and the deletion of their rows before a copy that replaces them.
    internal sealed class SqliteTableSetWriter : ITableSetWriter
    {
        internal const string KeysUnreadable = "The foreign keys of this file can't be read, so its tables can't be filled together.";

        // A key keeps the other table's name as it was typed: NOCASE, as SQLite compares names, finds the table's own spelling.
        private const string KeysSql = $@"
SELECT m.name AS FromTable, coalesce(t.name, k.""table"") AS ToTable
FROM (SELECT name FROM sqlite_schema WHERE type = 'table' AND {SqliteVirtualTable.IsOrdinarySql}) AS m
JOIN temp.pragma_foreign_key_list(m.name) AS k
LEFT JOIN sqlite_schema AS t ON t.type = 'table' AND t.name = k.""table"" COLLATE NOCASE;";

        private readonly SqliteFolder _folder;
        private readonly SqliteWorkPlaces _places;
        private readonly string? _database;
        private readonly SqliteConnection? _connection;

        // database and connection: null for a client without one (the connect test).
        public SqliteTableSetWriter(SqliteFolder folder, SqliteWorkPlaces places, string? database, SqliteConnection? connection)
        {
            _folder = folder;
            _places = places;
            _database = database;
            _connection = connection;
        }

        // Others only in a test.
        internal TimeSpan Timeout { get; init; } = SqliteTableEditor.UsualTimeout;
        internal TimeSpan? SavePatience { get; init; }

        public Task<TableSetKeys> ReadKeys(string schema, IReadOnlyList<string> tables, CancellationToken ct = default)
        {
            CheckSchema(schema);
            return SqliteReads.Run(_connection ?? throw new ArgumentException("No database is chosen."), connection =>
            {
                // Every ordinary table is asked, so one that may not be spoils the whole answer.
                if (SqliteVirtualTable.Look(connection) == SqliteVirtualTable.Catalog.OddNames || SqliteForeignKeys.TablesWithTooMany(connection).Count > 0)
                {
                    throw new InvalidScriptException(KeysUnreadable);
                }
                var picked = tables.ToHashSet(StringComparer.OrdinalIgnoreCase);
                return new TableSetKeys
                {
                    IgnoreCase = true,
                    Keys = connection.Query<(string FromTable, string ToTable)>(KeysSql)
                        .Where(key => picked.Contains(key.FromTable) || picked.Contains(key.ToTable))
                        .Select(key => new TableSetKey(SqliteSchemaReader.MainSchema, key.FromTable, SqliteSchemaReader.MainSchema, key.ToTable))
                        .Distinct()
                        .ToList()
                };
            }, ct);
        }

        public async Task Empty(string schema, IReadOnlyList<string> tables, CancellationToken ct = default)
        {
            if (!_places.Options.AllowWrites)
            {
                throw new FeatureNotAvailableException(ServerType.SQLite, DatabaseFeature.CopyTable);
            }
            var database = _database ?? throw new ArgumentException("No database is chosen.");
            CheckSchema(schema);
            ct.ThrowIfCancellationRequested();

            // Nothing to do beside the work, so the second part only waits for it to end.
            await SqliteFillingRun.RunAsync<bool>(_places, _folder, database, (work, answer) =>
            {
                using var fill = new SqliteTableFill(work) { SavePatience = SavePatience ?? SqliteTableFill.UsualSavePatience };
                fill.Begin();
                // All of them are looked up before the first row goes.
                var targets = tables.Select(table => SqliteEditTable.Read(work, schema, table)).ToList();
                foreach (var target in targets)
                {
                    if (target.ReadOnlyReason is { } reason)
                    {
                        throw new InvalidScriptException(reason);
                    }
                }
                foreach (var target in targets)
                {
                    work.ThrowIfMustStop();
                    work.Execute($"DELETE FROM {target.Quoted}");
                    // A trigger can keep rows without an error (RAISE(IGNORE)).
                    if (SqliteEditTable.Rows(work, $"SELECT EXISTS (SELECT 1 FROM {target.Quoted})", null)[0][0] != "0")
                    {
                        throw new InvalidScriptException(TableSetMessages.RowsStayed(target.Name));
                    }
                }
                answer(true);
                fill.Save();
            }, over => over, Timeout, SqliteTableCopier.NoFreePlace, ct);
        }

        private static void CheckSchema(string schema)
        {
            if (schema != SqliteSchemaReader.MainSchema)
            {
                throw new InvalidScriptException("A SQLite file has one schema: main.");
            }
        }
    }
}
