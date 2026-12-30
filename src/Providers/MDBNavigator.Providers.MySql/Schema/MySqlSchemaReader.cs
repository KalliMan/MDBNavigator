using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Schema;
using MySqlConnector;

namespace MDBNavigator.Providers.MySql
{
    // In MySQL a database and a schema are the same thing: "databaseSchema" of every object is the name of the database it is in,
    // and the connection's open database (DATABASE()) is the one whose objects are listed. Names are case-sensitive on Linux
    // servers, so they are passed on as they came from the list.
    internal sealed class MySqlSchemaReader : ISchemaReader
    {
        private readonly MySqlConnection _connection;
        private readonly MySqlServerInfo _server;

        public MySqlSchemaReader(MySqlConnection connection, MySqlServerInfo server)
        {
            _connection = connection;
            _server = server;
        }

        // The server lists only the databases the user has some right in. They have no creation date to sort by, so by name,
        // with the server's own four last (as PostgreSQL's templates and SQL Server's system databases are).
        public async Task<IEnumerable<DbDatabase>> GetDatabases(CancellationToken ct = default)
            => await _connection.QueryAsync<DbDatabase>(MySqlCommands.Command(@"
SELECT SCHEMA_NAME AS InternalId, SCHEMA_NAME AS Name
FROM information_schema.SCHEMATA
ORDER BY SCHEMA_NAME IN ('information_schema', 'performance_schema', 'mysql', 'sys'), SCHEMA_NAME;", ct: ct));

        // 'SYSTEM VERSIONED': MariaDB's tables with history. Its SEQUENCE rows are left out.
        public async Task<IEnumerable<DbTable>> GetTables(CancellationToken ct = default)
            => await _connection.QueryAsync<DbTable>(MySqlCommands.Command(ObjectsQuery("'BASE TABLE', 'SYSTEM VERSIONED'"), ct: ct));

        // 'SYSTEM VIEW': what information_schema consists of. Without it that database's node would be empty.
        public async Task<IEnumerable<DbView>> GetViews(CancellationToken ct = default)
            => await _connection.QueryAsync<DbView>(MySqlCommands.Command(ObjectsQuery("'VIEW', 'SYSTEM VIEW'"), ct: ct));

        // The types are constants, never input. TABLE_SCHEMA = DATABASE() is never true without an open database, so the
        // lists are then empty, not an error.
        private static string ObjectsQuery(string types) => $@"
SELECT TABLE_SCHEMA AS DatabaseSchema, TABLE_NAME AS Name
FROM information_schema.TABLES
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_TYPE IN ({types})
ORDER BY TABLE_NAME;";

        // A user sees the routines they have a right on (and none with only SELECT).
        // The second schema condition is for MariaDB, which compares ROUTINE_SCHEMA ignoring case and accents once the query has an
        // ORDER BY: on a server that tells names apart by case (Linux), the routines of casetest and CaseTest, and with
        // lower_case_table_names 1 also those of cafe and café, would be mixed. With lower_case_table_names 0 the bytes are
        // compared. With 1 or 2 (Windows, macOS) the stored name and DATABASE() may differ in case, and an exact comparison would
        // empty the list: there the bytes of the lower-case names are compared, which still tells an accent. Bytes and not a COLLATE:
        // MySQL refuses a COLLATE here on such a server, also in the half it doesn't need.
        public Task<IEnumerable<DbProcedure>> GetStoredProcedures(CancellationToken ct = default)
            => RoutinesAsync("PROCEDURE", ProcedureType.Procedure, ct);

        public Task<IEnumerable<DbProcedure>> GetFunctions(CancellationToken ct = default)
            => RoutinesAsync("FUNCTION", ProcedureType.Function, ct);

        private async Task<IEnumerable<DbProcedure>> RoutinesAsync(string routineType, ProcedureType procedureType, CancellationToken ct)
            => await _connection.QueryAsync<DbProcedure>(MySqlCommands.Command(@"
SELECT ROUTINE_SCHEMA AS DatabaseSchema, ROUTINE_NAME AS Name, @ProcedureType AS ProcedureType
FROM information_schema.ROUTINES
WHERE ROUTINE_SCHEMA = DATABASE()
  AND CASE WHEN @@lower_case_table_names = 0
           THEN CAST(ROUTINE_SCHEMA AS BINARY) = CAST(DATABASE() AS BINARY)
           ELSE CAST(LOWER(ROUTINE_SCHEMA) AS BINARY) = CAST(LOWER(DATABASE()) AS BINARY) END
  AND ROUTINE_TYPE = @RoutineType
ORDER BY ROUTINE_NAME;", new { ProcedureType = (int)procedureType, RoutineType = routineType }, ct));

        // A name that isn't a table gives three empty lists, as for PostgreSQL.
        public async Task<TableDefinition> GetTableDefinition(string schema, string table, CancellationToken ct = default)
        {
            using var multi = await _connection.QueryMultipleAsync(MySqlCommands.Command(
                ColumnsAndIndexesQuery + (_server.IsMariaDb ? MariaDbConstraintsQuery : MySqlConstraintsQuery),
                new { Schema = schema, Table = table }, ct));
            return new TableDefinition
            {
                Columns = await multi.ReadAsync<TableColumn>(),
                Indexes = await multi.ReadAsync<TableIndex>(),
                Constraints = await multi.ReadAsync<TableConstraint>()
            };
        }

        // The full type as the server writes it ("int unsigned", "enum('A','b''c')"), so there is no MaxLength.
        // One row per index column in STATISTICS, so grouped. A unique index is listed as type 3 (unique constraint):
        // neither server tells a unique index from a unique constraint. The order must not use the alias IndexType:
        // MariaDB refuses that (error 1247).
        private const string ColumnsAndIndexesQuery = @"
SELECT COLUMN_NAME AS ColumnName, COLUMN_TYPE AS DataType, IS_NULLABLE = 'YES' AS IsNullable
FROM information_schema.COLUMNS
WHERE TABLE_SCHEMA = @Schema AND TABLE_NAME = @Table
ORDER BY ORDINAL_POSITION;

SELECT INDEX_NAME AS IndexName,
       MAX(NON_UNIQUE) = 0 AS IsUnique,
       CASE WHEN INDEX_NAME = 'PRIMARY' THEN 2 WHEN MAX(NON_UNIQUE) = 0 THEN 3 ELSE 0 END AS IndexType
FROM information_schema.STATISTICS
WHERE TABLE_SCHEMA = @Schema AND TABLE_NAME = @Table
GROUP BY INDEX_NAME
ORDER BY INDEX_NAME <> 'PRIMARY', MAX(NON_UNIQUE), INDEX_NAME;
";

        // MySQL. It can't use MariaDB's query: its CHECK_CONSTRAINTS doesn't name the table.
        private const string MySqlConstraintsQuery = @"
SELECT CONSTRAINT_NAME AS ConstraintName, CONSTRAINT_TYPE AS ConstraintType
FROM information_schema.TABLE_CONSTRAINTS
WHERE TABLE_SCHEMA = @Schema AND TABLE_NAME = @Table
ORDER BY FIELD(CONSTRAINT_TYPE, 'PRIMARY KEY', 'UNIQUE', 'FOREIGN KEY', 'CHECK'), CONSTRAINT_NAME;";

        // MariaDB. Its TABLE_CONSTRAINTS is empty for a user who may only read, which would look like "this table has none";
        // these two views aren't.
        private const string MariaDbConstraintsQuery = @"
SELECT ConstraintName, ConstraintType
FROM (
    SELECT DISTINCT CONSTRAINT_NAME AS ConstraintName,
           CASE WHEN REFERENCED_TABLE_NAME IS NOT NULL THEN 'FOREIGN KEY'
                WHEN CONSTRAINT_NAME = 'PRIMARY' THEN 'PRIMARY KEY'
                ELSE 'UNIQUE' END AS ConstraintType
    FROM information_schema.KEY_COLUMN_USAGE
    WHERE TABLE_SCHEMA = @Schema AND TABLE_NAME = @Table
    UNION ALL
    SELECT CONSTRAINT_NAME, 'CHECK'
    FROM information_schema.CHECK_CONSTRAINTS
    WHERE CONSTRAINT_SCHEMA = @Schema AND TABLE_NAME = @Table
) AS c
ORDER BY FIELD(ConstraintType, 'PRIMARY KEY', 'UNIQUE', 'FOREIGN KEY', 'CHECK'), ConstraintName;";

        // The open database's tables (MariaDB's with history too; no views, no sequences) with their columns, and the foreign keys
        // between them. One round trip; MySqlDiagram keeps the caps and drops the keys that can't be drawn. Without an open
        // database the diagram is empty.
        public async Task<DatabaseDiagram> GetDiagram(CancellationToken ct = default)
        {
            using var multi = await _connection.QueryMultipleAsync(MySqlCommands.Command(DiagramQuery,
                new { Tables = MySqlDiagram.MaxTables + 1, Rows = MySqlDiagram.MaxColumnRows + 1 }, ct));
            var database = await multi.ReadSingleAsync<MySqlDiagramDatabaseRow>();
            var tables = (await multi.ReadAsync<string>()).ToList();
            var columns = (await multi.ReadAsync<MySqlDiagramColumnRow>()).ToList();
            var keys = await multi.ReadAsync<MySqlDiagramKeyRow>();

            return database.Name is { } name
                ? MySqlDiagram.Build(name, database.LowerCaseNames, tables, columns, keys)
                : new DatabaseDiagram { Tables = [], ForeignKeys = [], Truncated = false };
        }

        // The first MaxTables + 1 tables by name, for the three reads below. Each joins it by the name and by its bytes: MariaDB
        // compares information_schema's names without case and accents, so by the name alone film would get Film's columns
        // too, and cafe café's. For the same reason the order has the bytes after the name: MariaDB would put film and Film in
        // any order. A derived table of at most 201 rows, not all of TABLES: MariaDB took 15 s near the caps to join the whole of
        // TABLES with COLUMNS (2.10f); this read takes about as long as COLUMNS alone.
        private const string DiagramTables = @"(
    SELECT TABLE_NAME
    FROM information_schema.TABLES
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_TYPE IN ('BASE TABLE', 'SYSTEM VERSIONED')
    ORDER BY TABLE_NAME, CAST(TABLE_NAME AS BINARY)
    LIMIT @Tables) AS t";

        // The tables are read on their own as well: a user may see a table and none of its columns (MySQL: TRIGGER on the table
        // alone), and such a table has no column rows but must still be drawn and counted, or with 201 tables the diagram would
        // say that nothing was left out. Not a LEFT JOIN of COLUMNS: MariaDB then reads the columns of every database on the
        // server (0.7 to 0.9 s instead of 0.15 s, measured). COLUMN_TYPE is the full type, as the tree shows it.
        // CONSTRAINT_NAME 'PRIMARY' is the primary key: no other key may have that name, in any case. (COLUMN_KEY 'PRI' isn't:
        // the servers say it of a unique NOT NULL column of a table without a primary key.) A key's columns come in the key's
        // order. Whether a key points into this database is decided in MySqlDiagram, not here: MariaDB calls
        // REFERENCED_TABLE_SCHEMA equal to DATABASE() for cafe and café.
        private const string DiagramQuery = $@"
SELECT DATABASE() AS Name, @@lower_case_table_names AS LowerCaseNames;

SELECT t.TABLE_NAME
FROM {DiagramTables}
ORDER BY t.TABLE_NAME, CAST(t.TABLE_NAME AS BINARY);

SELECT t.TABLE_NAME AS TableName, c.COLUMN_NAME AS Name, c.COLUMN_TYPE AS DataType, c.IS_NULLABLE = 'YES' AS IsNullable
FROM {DiagramTables}
JOIN information_schema.COLUMNS AS c
  ON c.TABLE_SCHEMA = DATABASE() AND c.TABLE_NAME = t.TABLE_NAME AND CAST(c.TABLE_NAME AS BINARY) = CAST(t.TABLE_NAME AS BINARY)
ORDER BY t.TABLE_NAME, CAST(t.TABLE_NAME AS BINARY), c.ORDINAL_POSITION
LIMIT @Rows;

SELECT t.TABLE_NAME AS TableName, k.CONSTRAINT_NAME AS Name, k.COLUMN_NAME AS ColumnName,
       k.REFERENCED_TABLE_SCHEMA AS ToSchema, k.REFERENCED_TABLE_NAME AS ToTable, k.REFERENCED_COLUMN_NAME AS ToColumn
FROM {DiagramTables}
JOIN information_schema.KEY_COLUMN_USAGE AS k
  ON k.TABLE_SCHEMA = DATABASE() AND k.TABLE_NAME = t.TABLE_NAME AND CAST(k.TABLE_NAME AS BINARY) = CAST(t.TABLE_NAME AS BINARY)
WHERE k.REFERENCED_TABLE_NAME IS NOT NULL OR k.CONSTRAINT_NAME = 'PRIMARY'
ORDER BY t.TABLE_NAME, CAST(t.TABLE_NAME AS BINARY), k.CONSTRAINT_NAME, k.ORDINAL_POSITION;";

        // PostgreSQL's and SQL Server's caps.
        private const int MaxCompletionColumns = 50_000;
        private const int MaxCompletionFunctions = 5_000;

        // The open database's names, as the tree lists them: tables (with MariaDB's history tables), views (with information_schema's),
        // their columns, procedures and functions. The database is the only schema, so SearchPath and Schemas hold its name alone, and
        // no other database's objects are read: after another database's name completion offers nothing, and the Copy Table and Import
        // CSV dialogs can't pick a database the user didn't. Without an open database every list is empty.
        // Every object's Schema is DATABASE(), not TABLE_SCHEMA, so that it equals SearchPath exactly whatever lower_case_table_names is.
        // Tables and columns are read apart and joined here: MariaDB joins the two views by opening every table once per table
        // (15 s near the caps, 0.4 s apart). The relations' cap is the columns', as a relation without columns is one row elsewhere.
        // Columns and routines compare without case in MySQL, tables and databases only where lower_case_table_names isn't 0, so
        // CaseSensitive says that.
        public async Task<CompletionSchema> GetCompletionSchema(CancellationToken ct = default)
        {
            using var multi = await _connection.QueryMultipleAsync(MySqlCommands.Command(CompletionQuery,
                new { Columns = MaxCompletionColumns + 1, Functions = MaxCompletionFunctions + 1 }, ct));
            var database = await multi.ReadSingleAsync<CompletionDatabase>();
            var relations = (await multi.ReadAsync<CompletionRelationRow>()).ToList();
            var columns = (await multi.ReadAsync<CompletionColumnRow>()).ToList();
            var functions = (await multi.ReadAsync<CompletionFunctionRow>()).ToList();

            if (database.Name is not { } name)
            {
                return new CompletionSchema { SearchPath = [], Schemas = [], Relations = [], Functions = [], CaseSensitive = true, Truncated = false };
            }

            var columnsOf = columns.Take(MaxCompletionColumns)
                .GroupBy(column => column.TableName, StringComparer.Ordinal)
                .ToDictionary(table => table.Key, table => table.Select(column => new CompletionColumn { Name = column.Name, DataType = column.DataType }).ToList(), StringComparer.Ordinal);
            return new CompletionSchema
            {
                SearchPath = [name],
                Schemas = [name],
                Relations = relations.Take(MaxCompletionColumns)
                    .Select(relation => new CompletionRelation
                    {
                        Schema = name,
                        Name = relation.Name,
                        Kind = relation.Kind,
                        Columns = columnsOf.GetValueOrDefault(relation.Name) ?? []
                    })
                    .ToList(),
                Functions = functions.Take(MaxCompletionFunctions)
                    .Select(function => new CompletionFunction { Schema = name, Name = function.Name, Kind = function.Kind })
                    .ToList(),
                CaseSensitive = database.LowerCaseNames == 0,
                Truncated = relations.Count > MaxCompletionColumns || columns.Count > MaxCompletionColumns || functions.Count > MaxCompletionFunctions
            };
        }

        // The routines' condition is RoutinesAsync's, for MariaDB's comparison of ROUTINE_SCHEMA (see there). COLUMN_TYPE is the
        // full type, as the tree shows it.
        private const string CompletionQuery = @"
SELECT DATABASE() AS Name, @@lower_case_table_names AS LowerCaseNames;

SELECT TABLE_NAME AS Name, CASE WHEN TABLE_TYPE IN ('VIEW', 'SYSTEM VIEW') THEN 'view' ELSE 'table' END AS Kind
FROM information_schema.TABLES
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_TYPE IN ('BASE TABLE', 'SYSTEM VERSIONED', 'VIEW', 'SYSTEM VIEW')
ORDER BY TABLE_NAME
LIMIT @Columns;

SELECT TABLE_NAME AS TableName, COLUMN_NAME AS Name, COLUMN_TYPE AS DataType
FROM information_schema.COLUMNS
WHERE TABLE_SCHEMA = DATABASE()
ORDER BY TABLE_NAME, ORDINAL_POSITION
LIMIT @Columns;

SELECT ROUTINE_NAME AS Name, CASE ROUTINE_TYPE WHEN 'PROCEDURE' THEN 'procedure' ELSE 'function' END AS Kind
FROM information_schema.ROUTINES
WHERE ROUTINE_SCHEMA = DATABASE()
  AND CASE WHEN @@lower_case_table_names = 0
           THEN CAST(ROUTINE_SCHEMA AS BINARY) = CAST(DATABASE() AS BINARY)
           ELSE CAST(LOWER(ROUTINE_SCHEMA) AS BINARY) = CAST(LOWER(DATABASE()) AS BINARY) END
  AND ROUTINE_TYPE IN ('PROCEDURE', 'FUNCTION')
ORDER BY ROUTINE_NAME
LIMIT @Functions;";

        // One query for both servers, but for the column that says that an index isn't used by any query: MySQL calls such an index
        // invisible, MariaDB ignored. MySQL's column EXPRESSION doesn't exist on MariaDB, so an index on an expression gives a Key of null
        // (CONCAT with COLUMN_NAME, which is null then). The names are compared as bytes: MariaDB compares them without case and accents
        // and makes of IN ('Film', 'film') only 'Film', so film would have no indexes.
        public async Task<IReadOnlyList<IndexKey>> GetIndexKeys(IReadOnlyList<string> tables, CancellationToken ct = default)
            => tables.Count == 0 ? [] : (await _connection.QueryAsync<IndexKey>(MySqlCommands.Command($@"
SELECT TABLE_SCHEMA AS `Schema`, TABLE_NAME AS `Table`, INDEX_NAME AS Name,
       CASE WHEN INDEX_NAME = 'PRIMARY' THEN 'primary key' WHEN NON_UNIQUE = 0 THEN 'unique index' ELSE 'index' END AS Kind,
       CASE WHEN INDEX_TYPE = 'BTREE' THEN NULL ELSE LOWER(INDEX_TYPE) END AS Method,
       CONCAT(COLUMN_NAME, CASE WHEN SUB_PART IS NULL THEN '' ELSE CONCAT('(', SUB_PART, ')') END, CASE WHEN COLLATION = 'D' THEN ' DESC' ELSE '' END) AS `Key`
FROM information_schema.STATISTICS
WHERE TABLE_SCHEMA = DATABASE() AND CAST(TABLE_NAME AS BINARY) IN @Tables AND {(_server.IsMariaDb ? "IGNORED = 'NO'" : "IS_VISIBLE = 'YES'")}
ORDER BY TABLE_NAME, CAST(TABLE_NAME AS BINARY), INDEX_NAME <> 'PRIMARY', INDEX_NAME, SEQ_IN_INDEX;", new { Tables = tables }, ct))).ToList();

        private sealed class CompletionDatabase
        {
            public string? Name { get; init; }
            public long LowerCaseNames { get; init; }
        }

        private sealed class CompletionRelationRow
        {
            public string Name { get; init; } = "";
            public string Kind { get; init; } = "";
        }

        private sealed class CompletionColumnRow
        {
            public string TableName { get; init; } = "";
            public string Name { get; init; } = "";
            public string DataType { get; init; } = "";
        }

        private sealed class CompletionFunctionRow
        {
            public string Name { get; init; } = "";
            public string Kind { get; init; } = "";
        }
    }
}
