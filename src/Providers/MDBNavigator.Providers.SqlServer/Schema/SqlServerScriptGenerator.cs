using Dapper;
using MDBNavigator.Providers.Abstractions;
using Microsoft.Data.SqlClient;
using static MDBNavigator.Providers.SqlServer.SqlServerIdentifier;

namespace MDBNavigator.Providers.SqlServer
{
    // Scripts for the tree's menu: the templates here, the catalog reads here, and the text built from the catalog's rows
    // in SqlServerTableScript and SqlServerModuleScript.
    internal sealed class SqlServerScriptGenerator : IDatabaseScriptGenerator
    {
        private readonly SqlConnection _connection;

        // As the tree lists them (SqlServerSchemaReader): T-SQL and CLR procedures; scalar, inline table-valued and
        // multi-statement functions, and CLR ones.
        internal const string ProcedureTypes = "'P', 'PC'";
        internal const string FunctionTypes = "'FN', 'IF', 'TF', 'FS', 'FT'";
        private const string RoutineTypes = ProcedureTypes + ", " + FunctionTypes;

        public SqlServerScriptGenerator(SqlConnection connection)
        {
            _connection = connection;
        }

        public string GetTopNTableRecordsScript(string schema, string table, int? recordsNumber)
        {
            var top = recordsNumber is > -1 ? $"TOP ({recordsNumber}) " : "";
            return $"SELECT {top}* FROM {QualifiedInput(schema, table)}";
        }

        public string GetCreateNewTableScript(string schema)
            => $"""
                CREATE TABLE {QuoteInput(schema, nameof(schema))}.[MyTable]
                (
                    [Id] int IDENTITY(1,1) NOT NULL,
                    CONSTRAINT [PK_MyTable] PRIMARY KEY ([Id])
                );
                """.ReplaceLineEndings("\n");

        public string GetDropTableScript(string schema, string table)
            => $"DROP TABLE {QualifiedInput(schema, table)};";

        public string GetDropViewScript(string schema, string name)
            => $"DROP VIEW {QualifiedInput(schema, name)};";

        // The module templates end with GO, as the definitions do: the statement takes in everything up to the end of its
        // batch, so a call the user adds below needs it.
        public string GetCreateStoredProcedureScript(string schema)
        {
            var quotedSchema = QuoteInput(schema, nameof(schema));
            return $"""
                CREATE OR ALTER PROCEDURE {quotedSchema}.[MyProcName]
                    @Id int,
                    @Status nvarchar(255) OUTPUT
                AS
                BEGIN
                    SET NOCOUNT ON;

                    UPDATE {quotedSchema}.[Orders] SET [ProcessedAt] = SYSDATETIME() WHERE [Id] = @Id;
                    SET @Status = N'SUCCESS';
                END;
                GO

                """.ReplaceLineEndings("\n");
        }

        public string GetCreateFunctionScript(string schema)
            => $"""
                CREATE OR ALTER FUNCTION {QuoteInput(schema, nameof(schema))}.[MyFuncName] (@Id int)
                RETURNS nvarchar(255)
                AS
                BEGIN
                    DECLARE @Status nvarchar(255);
                    SET @Status = N'SUCCESS';
                    RETURN @Status;
                END;
                GO

                """.ReplaceLineEndings("\n");

        public string GetCreateViewScript(string schema)
            => $"""
                CREATE OR ALTER VIEW {QuoteInput(schema, nameof(schema))}.[MyView]
                AS
                SELECT -- columns
                FROM   -- tables
                WHERE  -- conditions
                GO

                """.ReplaceLineEndings("\n");

        // The database scripts, run from another database. Ending other people's sessions stands only in comments, which go through
        // InComment: a name with a line break must not leave them.
        public string GetCreateDatabaseScript() => "CREATE DATABASE [MyDatabase];";

        public string GetDropDatabaseScript(string name)
        {
            var database = QuoteInput(name, nameof(name));
            return string.Join('\n',
                "-- This deletes the database with everything in it, and can't be undone.",
                "-- SQL Server refuses while someone else is using it. To end their sessions first, take the dashes off the next line.",
                $"-- ALTER DATABASE {InComment(database)} SET SINGLE_USER WITH ROLLBACK IMMEDIATE;",
                $"DROP DATABASE {database};");
        }

        public Task<string> GetRenameDatabaseScript(string name, CancellationToken ct = default)
        {
            var database = QuoteInput(name, nameof(name));
            var renamed = Quote(name + "_new");
            // Joined, not a raw string: replacing line endings in it would also change a line break inside a name.
            return Task.FromResult(string.Join('\n',
                "-- SQL Server refuses while someone else is using the database. To end their sessions first, take the dashes off both lines that begin with ALTER.",
                "-- The database's files keep their names on the disk.",
                $"-- ALTER DATABASE {InComment(database)} SET SINGLE_USER WITH ROLLBACK IMMEDIATE;",
                $"ALTER DATABASE {database} MODIFY NAME = {renamed};",
                $"-- ALTER DATABASE {InComment(renamed)} SET MULTI_USER;"));
        }

        public Task<string> GetProcedureDefinition(string schema, string name, CancellationToken ct = default)
            => GetDefinition("Routine", RoutineTypes, schema, name, ct);

        public Task<string> GetViewDefinition(string schema, string name, CancellationToken ct = default)
            => GetDefinition("View", "'V'", schema, name, ct);

        // The tree uses one endpoint for procedures and functions, so the catalog says which keyword it is. There are no
        // overloads in SQL Server.
        public async Task<string> GetDropProcedureScript(string schema, string name, CancellationToken ct = default)
        {
            var qualifiedName = QualifiedInput(schema, name);
            var isProcedure = await _connection.ExecuteScalarAsync<bool?>(SqlServerCommands.Command($@"
SELECT CAST(CASE WHEN o.type IN ({ProcedureTypes}) THEN 1 ELSE 0 END AS bit)
FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id
WHERE s.name = @Schema AND o.name = @Name AND o.type IN ({RoutineTypes});", new { Schema = schema, Name = name }, ct))
                ?? throw new DatabaseObjectNotFoundException($"Routine {schema}.{name} was not found.");

            return $"DROP {(isProcedure ? "PROCEDURE" : "FUNCTION")} {qualifiedName};";
        }

        public async Task<string> GetCreateTableScript(string schema, string table, CancellationToken ct = default)
            => SqlServerTableScript.Create(await ReadTableAsync(_connection, schema, table, ct));

        public async Task<string> GetInsertTableScript(string schema, string table, CancellationToken ct = default)
            => SqlServerTableScript.Insert(await ReadTableAsync(_connection, schema, table, ct));

        private static string QualifiedInput(string schema, string name)
            => $"{QuoteInput(schema, nameof(schema))}.{QuoteInput(name, nameof(name))}";

        // Also for SqlServerTableCopier, which reads in its transactions.
        internal static async Task<SqlServerTableParts> ReadTableAsync(SqlConnection connection, string schema, string table, CancellationToken ct,
            SqlTransaction? transaction = null, int? timeout = null)
        {
            using var multi = await connection.QueryMultipleAsync(SqlServerCommands.Command(TableSql, new { Schema = schema, Table = table }, ct, transaction, timeout));
            return new SqlServerTableParts
            {
                Table = await multi.ReadSingleOrDefaultAsync<SqlServerTableInfo>()
                    ?? throw new DatabaseObjectNotFoundException($"Table {schema}.{table} was not found."),
                Columns = (await multi.ReadAsync<SqlServerColumnInfo>()).AsList(),
                Indexes = (await multi.ReadAsync<SqlServerIndexInfo>()).AsList(),
                IndexColumns = (await multi.ReadAsync<SqlServerIndexColumnInfo>()).AsList(),
                Checks = (await multi.ReadAsync<SqlServerCheckInfo>()).AsList(),
                ForeignKeys = (await multi.ReadAsync<SqlServerForeignKeyInfo>()).AsList(),
                ForeignKeyColumns = (await multi.ReadAsync<SqlServerForeignKeyColumnInfo>()).AsList(),
                LeftOut = (await multi.ReadAsync<SqlServerLeftOutInfo>()).AsList(),
                InsertTriggers = (await multi.ReadAsync<SqlServerInsertTriggerInfo>()).AsList()
            };
        }

        // types: the sys.objects.type values of what is looked for. Null when there is no such object. Also for Convert to….
        internal static Task<SqlServerModuleInfo?> ReadModuleAsync(SqlConnection connection, string types, string schema, string name, CancellationToken ct)
            => connection.QuerySingleOrDefaultAsync<SqlServerModuleInfo?>(SqlServerCommands.Command($@"
DECLARE @id int = (SELECT o.object_id FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id
    WHERE s.name = @Schema AND o.name = @Name AND o.type IN ({types}));
{ModuleSql}", new { Schema = schema, Name = name }, ct));

        private async Task<string> GetDefinition(string kind, string types, string schema, string name, CancellationToken ct)
        {
            var module = await ReadModuleAsync(_connection, types, schema, name, ct)
                ?? throw new DatabaseObjectNotFoundException($"{kind} {schema}.{name} was not found.");
            using var multi = await _connection.QueryMultipleAsync(SqlServerCommands.Command($@"
{IndexesSql}
{ViewLeftOutSql}", new { id = module.Id }, ct));
            var indexes = (await multi.ReadAsync<SqlServerIndexInfo>()).AsList();
            var indexColumns = (await multi.ReadAsync<SqlServerIndexColumnInfo>()).AsList();
            var notMadeAgain = (await multi.ReadAsync<SqlServerLeftOutInfo>()).AsList();
            var view = Qualified(module.Schema, module.Name);
            return SqlServerModuleScript.Definition(module,
                [.. SqlServerTableScript.Indexes(view, indexes, indexColumns), .. SqlServerTableScript.DisabledIndexes(view, indexes)], notMadeAgain);
        }

        // An encrypted module's definition is NULL, and so is one the login may not see; IsEncrypted tells them apart. A CLR
        // module has no row in sys.sql_modules at all.
        private const string ModuleSql = @"
SELECT o.object_id AS Id, s.name AS [Schema], o.name AS Name, m.definition AS Definition,
       CAST(ISNULL(OBJECTPROPERTY(o.object_id, 'IsEncrypted'), 0) AS bit) AS IsEncrypted,
       ISNULL(m.uses_quoted_identifier, 1) AS UsesQuotedIdentifier, ISNULL(m.uses_ansi_nulls, 1) AS UsesAnsiNulls,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.numbered_procedures n WHERE n.object_id = o.object_id) THEN 1 ELSE 0 END AS bit) AS HasNumberedProcedures,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.crypt_properties cp WHERE cp.class = 1 AND cp.major_id = o.object_id) THEN 1 ELSE 0 END AS bit) AS IsSigned,
       a.name AS AssemblyName, CONCAT(am.assembly_class, N'.', am.assembly_method) AS AssemblyMember
FROM sys.objects o
JOIN sys.schemas s ON s.schema_id = o.schema_id
LEFT JOIN sys.sql_modules m ON m.object_id = o.object_id
LEFT JOIN sys.assembly_modules am ON am.object_id = o.object_id
LEFT JOIN sys.assemblies a ON a.assembly_id = am.assembly_id
WHERE o.object_id = @id;";

        // The indexes of the table or view @id that a script can make, then their columns. Not here: the heap (type 0) and
        // the special ones, XML (3), spatial (4) and later types; LeftOutSql names those.
        // Nor an index over a graph table's own columns: SQL Server makes one by itself (GRAPH_UNIQUE_INDEX_...), and
        // LeftOutSql names the user's.
        // A memory-optimized table has no row or page locks and says OFF for both; the script's table is on disk and has them.
        // column_store_order_ordinal is new in SQL Server 2022. The name is looked up in the inner query's tables first and
        // then in the outer one, so on 2019 it is the 0 that missing supplies: one text for every version.
        private const string IndexesSql = @"
SELECT i.index_id AS Id, i.name AS Name, i.type AS Type, i.is_unique AS IsUnique, i.is_primary_key AS IsPrimaryKey,
       i.is_unique_constraint AS IsUniqueConstraint, ISNULL(kc.is_system_named, 0) AS IsSystemNamed,
       i.has_filter AS HasFilter, i.filter_definition AS Filter, i.ignore_dup_key AS IgnoreDupKey, i.fill_factor AS [FillFactor],
       i.is_padded AS IsPadded, ISNULL(mo.is_memory_optimized, i.allow_row_locks) AS AllowRowLocks,
       ISNULL(mo.is_memory_optimized, i.allow_page_locks) AS AllowPageLocks,
       i.optimize_for_sequential_key AS OptimizeForSequentialKey, ISNULL(st.no_recompute, 0) AS NoRecompute,
       i.compression_delay AS CompressionDelay, i.is_disabled AS IsDisabled
FROM sys.indexes i
LEFT JOIN sys.key_constraints kc ON kc.parent_object_id = i.object_id AND kc.unique_index_id = i.index_id
LEFT JOIN sys.stats st ON st.object_id = i.object_id AND st.stats_id = i.index_id
LEFT JOIN sys.tables mo ON mo.object_id = i.object_id AND mo.is_memory_optimized = 1
WHERE i.object_id = @id AND i.type IN (1, 2, 5, 6, 7) AND i.is_hypothetical = 0
  AND NOT EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                  WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND c.graph_type IS NOT NULL)
ORDER BY i.index_id;

SELECT x.*
FROM (SELECT CAST(0 AS tinyint) AS column_store_order_ordinal) AS missing
CROSS APPLY (
    SELECT ic.index_id AS IndexId, c.name AS Name, ic.key_ordinal AS KeyOrdinal,
           ic.is_descending_key AS IsDescending, ic.is_included_column AS IsIncluded, column_store_order_ordinal AS OrderOrdinal,
           ic.index_column_id AS Position
    FROM sys.index_columns ic
    JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
    WHERE ic.object_id = @id) AS x
ORDER BY x.IndexId, x.Position;";

        // What an indexed view loses for good when its definition is run: altering a view drops its indexes, and these go with
        // them (checked; its own permissions and descriptions stay). Empty for any other view, procedure or function.
        private const string ViewLeftOutSql = @"
SELECT x.What, x.Name
FROM (
    SELECT 1 AS Place, N'statistics' AS What, st.name AS Name FROM sys.stats st WHERE st.object_id = @id AND st.user_created = 1
    UNION ALL
    SELECT 2, N'a full-text index', NULL FROM sys.fulltext_indexes f WHERE f.object_id = @id
    UNION ALL
    SELECT 3, N'partitioning', NULL
    WHERE EXISTS (SELECT 1 FROM sys.indexes i JOIN sys.data_spaces d ON d.data_space_id = i.data_space_id WHERE i.object_id = @id AND d.type = 'PS')
    UNION ALL
    SELECT 4, N'filegroups', NULL
    WHERE EXISTS (SELECT 1 FROM sys.indexes i JOIN sys.data_spaces d ON d.data_space_id = i.data_space_id WHERE i.object_id = @id AND d.type = 'FG' AND d.is_default = 0)
    UNION ALL
    SELECT 5, N'compression', NULL WHERE EXISTS (SELECT 1 FROM sys.partitions p WHERE p.object_id = @id AND p.data_compression IN (1, 2))
    UNION ALL
    SELECT 6, N'descriptions of the indexes', NULL WHERE EXISTS (SELECT 1 FROM sys.extended_properties ep WHERE ep.class = 7 AND ep.major_id = @id)
) AS x
ORDER BY x.Place, x.Name;";

        // The main things a table may have that its script doesn't make. The script names only what this table really has.
        // Not looked for: XML compression, lock escalation, large values stored out of the row, sensitivity classifications,
        // and descriptions of the table's indexes and constraints.
        private const string LeftOutSql = @"
SELECT x.What, x.Name
FROM (
    SELECT 1 AS Place, N'triggers' AS What, tr.name AS Name FROM sys.triggers tr WHERE tr.parent_id = @id
    UNION ALL
    SELECT 2, N'permissions', NULL WHERE EXISTS (SELECT 1 FROM sys.database_permissions p WHERE p.class = 1 AND p.major_id = @id)
    UNION ALL
    SELECT 3, N'row-level security policies', pol.name FROM sys.security_policies pol
    WHERE EXISTS (SELECT 1 FROM sys.security_predicates pr WHERE pr.object_id = pol.object_id AND pr.target_object_id = @id)
    UNION ALL
    SELECT 4, N'system versioning', NULL FROM sys.tables t WHERE t.object_id = @id AND t.temporal_type = 2
    UNION ALL
    SELECT 5, N'a system-time period (its columns are ordinary ones here)', NULL FROM sys.periods p WHERE p.object_id = @id
    UNION ALL
    SELECT 6, N'the ledger (its columns are ordinary ones here)', NULL WHERE EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = @id AND c.generated_always_type > 2)
    UNION ALL
    SELECT 7, N'memory-optimized storage (this one is on disk)', NULL FROM sys.tables t WHERE t.object_id = @id AND t.is_memory_optimized = 1
    UNION ALL
    SELECT 8, N'external data (this one is an ordinary table)', NULL FROM sys.tables t WHERE t.object_id = @id AND t.is_external = 1
    UNION ALL
    SELECT 9, N'FILESTREAM storage', NULL WHERE EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = @id AND c.is_filestream = 1)
    UNION ALL
    SELECT 10, N'encryption of the columns', c.name FROM sys.columns c WHERE c.object_id = @id AND c.encryption_type IS NOT NULL
    UNION ALL
    SELECT 11, N'rules or defaults bound to the columns', c.name FROM sys.columns c
    WHERE c.object_id = @id AND (c.rule_object_id <> 0 OR OBJECTPROPERTY(c.default_object_id, 'IsDefault') = 1)
    UNION ALL
    SELECT 12, N'columns made with ANSI_PADDING OFF', c.name FROM sys.columns c
    WHERE c.object_id = @id AND c.is_ansi_padded = 0 AND c.system_type_id IN (165, 167, 173, 175)
    UNION ALL
    SELECT 13, N'special indexes (XML, spatial and the like)', i.name FROM sys.indexes i WHERE i.object_id = @id AND i.type NOT IN (0, 1, 2, 5, 6, 7)
    UNION ALL
    SELECT 13, N'indexes on graph columns', i.name FROM sys.indexes i
    WHERE i.object_id = @id AND i.name NOT LIKE N'GRAPH[_]UNIQUE[_]INDEX[_]%'
      AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                  WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND c.graph_type IS NOT NULL)
    UNION ALL
    SELECT 14, N'a full-text index', NULL FROM sys.fulltext_indexes f WHERE f.object_id = @id
    UNION ALL
    SELECT 15, N'edge constraints', e.name FROM sys.edge_constraints e WHERE e.parent_object_id = @id
    UNION ALL
    SELECT 16, N'statistics', st.name FROM sys.stats st WHERE st.object_id = @id AND st.user_created = 1
    UNION ALL
    SELECT 17, N'partitioning', NULL
    WHERE EXISTS (SELECT 1 FROM sys.indexes i JOIN sys.data_spaces d ON d.data_space_id = i.data_space_id WHERE i.object_id = @id AND d.type = 'PS')
    UNION ALL
    SELECT 18, N'filegroups', NULL
    WHERE EXISTS (SELECT 1 FROM sys.indexes i JOIN sys.data_spaces d ON d.data_space_id = i.data_space_id WHERE i.object_id = @id AND d.type = 'FG' AND d.is_default = 0)
       OR EXISTS (SELECT 1 FROM sys.tables t JOIN sys.data_spaces d ON d.data_space_id = t.lob_data_space_id WHERE t.object_id = @id AND d.is_default = 0)
    UNION ALL
    SELECT 19, N'compression', NULL WHERE EXISTS (SELECT 1 FROM sys.partitions p WHERE p.object_id = @id AND p.data_compression IN (1, 2, 4))
    UNION ALL
    SELECT 20, N'change tracking', NULL FROM sys.change_tracking_tables ct WHERE ct.object_id = @id
    UNION ALL
    SELECT 21, N'change data capture', NULL FROM sys.tables t WHERE t.object_id = @id AND t.is_tracked_by_cdc = 1
    UNION ALL
    SELECT 22, N'descriptions (extended properties)', NULL WHERE EXISTS (SELECT 1 FROM sys.extended_properties ep WHERE ep.class = 1 AND ep.major_id = @id)
) AS x
ORDER BY x.Place, x.Name;";

        // IsDefinitionHidden: without VIEW DEFINITION the catalog also hides the table's security policies and other people's
        // permissions, so LeftOutSql can't name them; the script says that it may be missing things.
        // Names are compared with the database's collation, as SQL Server itself resolves them; the script has the catalog's.
        // Collation: only for character types, and not for an alias type, whose collation is its own (a COLLATE is refused).
        // system_type_id 189: rowversion.
        // The catalog hides a user-defined type, and an XML schema collection, from a login without a permission on it. So t is
        // joined from the outside, and b is the base type for when it is hidden (a CLR type has none): an inner join would lose
        // the column without a word.
        private const string TableSql = $@"
DECLARE @id int = (SELECT t.object_id FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE s.name = @Schema AND t.name = @Table);

SELECT s.name AS [Schema], t.name AS Name, t.is_node AS IsNode, t.is_edge AS IsEdge,
       CAST(CASE WHEN HAS_PERMS_BY_NAME(QUOTENAME(s.name) + N'.' + QUOTENAME(t.name), 'OBJECT', 'VIEW DEFINITION') = 0 THEN 1 ELSE 0 END AS bit) AS IsDefinitionHidden,
       t.is_memory_optimized AS IsMemoryOptimized,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.security_predicates pr JOIN sys.security_policies pol ON pol.object_id = pr.object_id
                              WHERE pr.target_object_id = t.object_id AND pr.predicate_type = 0 AND pol.is_enabled = 1) THEN 1 ELSE 0 END AS bit) AS HasRowFilter
FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
WHERE t.object_id = @id;

SELECT c.name AS Name, COALESCE(t.name, b.name, N'') AS TypeName, ISNULL(ts.name, N'') AS TypeSchema,
       ISNULL(t.is_user_defined, 0) AS IsUserDefinedType, CAST(CASE WHEN t.name IS NULL THEN 1 ELSE 0 END AS bit) AS IsTypeHidden,
       CAST(CASE WHEN c.system_type_id = 189 THEN 1 ELSE 0 END AS bit) AS IsRowVersion,
       c.max_length AS MaxLength, c.precision AS Precision, c.scale AS Scale,
       xs.name AS XmlCollectionSchema, xc.name AS XmlCollection, c.is_xml_document AS IsXmlDocument,
       CAST(CASE WHEN c.xml_collection_id <> 0 AND xc.name IS NULL THEN 1 ELSE 0 END AS bit) AS IsXmlCollectionHidden,
       CASE WHEN ISNULL(t.is_user_defined, 0) = 0 AND COALESCE(t.name, b.name) IN (N'char', N'varchar', N'text', N'nchar', N'nvarchar', N'ntext', N'sysname')
             AND c.collation_name <> CAST(DATABASEPROPERTYEX(DB_NAME(), 'Collation') AS sysname) THEN c.collation_name END AS Collation,
       c.is_nullable AS IsNullable, c.is_rowguidcol AS IsRowGuidCol, c.is_sparse AS IsSparse, c.is_column_set AS IsColumnSet,
       mc.masking_function AS MaskingFunction,
       CAST(CASE WHEN c.generated_always_type <> 0 THEN 1 ELSE 0 END AS bit) AS IsGeneratedAlways, CAST(CASE WHEN c.graph_type IS NULL THEN 0 ELSE 1 END AS bit) AS IsGraphColumn,
       c.is_identity AS IsIdentity, CONVERT(nvarchar(40), idc.seed_value) AS IdentitySeed,
       CONVERT(nvarchar(40), idc.increment_value) AS IdentityIncrement, ISNULL(idc.is_not_for_replication, 0) AS IsIdentityNotForReplication,
       c.is_computed AS IsComputed, cc.definition AS ComputedDefinition, ISNULL(cc.is_persisted, 0) AS IsPersisted,
       CAST(CASE WHEN dc.object_id IS NULL THEN 0 ELSE 1 END AS bit) AS HasDefault, dc.name AS DefaultName,
       ISNULL(dc.is_system_named, 0) AS IsDefaultSystemNamed, dc.definition AS DefaultDefinition,
       CASE WHEN t.is_user_defined = 0 AND t.name <> N'sysname' THEN t.name ELSE TYPE_NAME(c.system_type_id) END AS BaseTypeName,
       c.collation_name AS ColumnCollation, CAST(COLLATIONPROPERTY(c.collation_name, 'CodePage') AS int) AS CodePage,
       c.is_ansi_padded AS IsAnsiPadded, CAST(CASE WHEN c.encryption_type IS NULL THEN 0 ELSE 1 END AS bit) AS IsEncrypted, c.is_masked AS IsMasked,
       {SqlServerMasking.IsMaskedForLogin} AS IsMaskedForLogin
FROM sys.columns c
LEFT JOIN sys.types t ON t.user_type_id = c.user_type_id
LEFT JOIN sys.types b ON b.user_type_id = c.system_type_id AND t.name IS NULL
LEFT JOIN sys.schemas ts ON ts.schema_id = t.schema_id
LEFT JOIN sys.xml_schema_collections xc ON xc.xml_collection_id = c.xml_collection_id AND c.xml_collection_id <> 0
LEFT JOIN sys.schemas xs ON xs.schema_id = xc.schema_id
LEFT JOIN sys.masked_columns mc ON mc.object_id = c.object_id AND mc.column_id = c.column_id
LEFT JOIN sys.identity_columns idc ON idc.object_id = c.object_id AND idc.column_id = c.column_id
LEFT JOIN sys.computed_columns cc ON cc.object_id = c.object_id AND cc.column_id = c.column_id
LEFT JOIN sys.default_constraints dc ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id
WHERE c.object_id = @id
ORDER BY c.column_id;
{IndexesSql}

SELECT ck.name AS Name, ck.is_system_named AS IsSystemNamed, ck.is_not_for_replication AS IsNotForReplication,
       ck.is_disabled AS IsDisabled, ck.definition AS Definition
FROM sys.check_constraints ck
WHERE ck.parent_object_id = @id
ORDER BY ck.object_id;

SELECT fk.object_id AS Id, fk.name AS Name, fk.is_system_named AS IsSystemNamed, fk.is_not_for_replication AS IsNotForReplication,
       fk.is_disabled AS IsDisabled, rs.name AS ReferencedSchema, rt.name AS ReferencedTable,
       fk.delete_referential_action_desc AS OnDelete, fk.update_referential_action_desc AS OnUpdate
FROM sys.foreign_keys fk
LEFT JOIN sys.tables rt ON rt.object_id = fk.referenced_object_id
LEFT JOIN sys.schemas rs ON rs.schema_id = rt.schema_id
WHERE fk.parent_object_id = @id
ORDER BY fk.object_id;

SELECT fc.constraint_object_id AS ForeignKeyId, pc.name AS Name, rc.name AS ReferencedName
FROM sys.foreign_key_columns fc
JOIN sys.columns pc ON pc.object_id = fc.parent_object_id AND pc.column_id = fc.parent_column_id
LEFT JOIN sys.columns rc ON rc.object_id = fc.referenced_object_id AND rc.column_id = fc.referenced_column_id
WHERE fc.parent_object_id = @id
ORDER BY fc.constraint_object_id, fc.constraint_column_id;
{LeftOutSql}

SELECT tr.name AS Name, tr.is_instead_of_trigger AS IsInsteadOf
FROM sys.triggers tr
WHERE tr.parent_id = @id AND tr.is_disabled = 0 AND EXISTS (SELECT 1 FROM sys.trigger_events e WHERE e.object_id = tr.object_id AND e.type = 1)
ORDER BY tr.name;";
    }
}
