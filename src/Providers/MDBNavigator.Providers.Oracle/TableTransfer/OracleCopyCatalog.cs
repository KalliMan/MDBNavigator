using Oracle.ManagedDataAccess.Client;
using System.Globalization;

namespace MDBNavigator.Providers.Oracle
{
    // What a copy, an import and a deletion need to know of a table, read in the transaction that then reads or writes it.
    internal static class OracleCopyCatalog
    {
        private const string TableQuery = @"
SELECT t.temporary, t.external, t.read_only, (SELECT COUNT(*) FROM sys.all_mviews m WHERE m.owner = t.owner AND m.container_name = t.table_name),
       t.partitioned, t.num_rows, o.object_id, TO_CHAR(o.created, 'YYYY-MM-DD HH24:MI:SS')
FROM sys.all_tables t
LEFT JOIN sys.all_objects o ON o.owner = t.owner AND o.object_name = t.table_name AND o.object_type = 'TABLE'
WHERE t.owner = :owner_name AND t.table_name = :object_name AND t.nested = 'NO' AND t.secondary = 'N' AND t.dropped = 'NO' AND (t.iot_type IS NULL OR t.iot_type = 'IOT')";

        // As OracleTableEditor's, with the definitions. DATA_DEFAULT is a LONG.
        private const string ColumnsQuery = @"
SELECT c.column_name, c.data_type, c.data_type_owner, c.data_precision, c.data_scale, c.data_length, c.char_length, c.char_used, c.nullable,
       c.virtual_column, c.default_length, c.collation, i.generation_type, i.identity_options, c.default_on_null, c.hidden_column, c.data_default
FROM sys.all_tab_cols c
LEFT JOIN sys.all_tab_identity_cols i ON i.owner = c.owner AND i.table_name = c.table_name AND i.column_name = c.column_name
WHERE c.owner = :owner_name AND c.table_name = :object_name AND c.user_generated = 'YES'
ORDER BY c.column_id NULLS LAST, c.internal_column_id";

        private const string KeyQuery = @"
SELECT k.column_name
FROM sys.all_constraints c
JOIN sys.all_cons_columns k ON k.owner = c.owner AND k.constraint_name = c.constraint_name AND k.table_name = c.table_name
WHERE c.owner = :owner_name AND c.table_name = :object_name AND c.constraint_type = 'P' AND c.status = 'ENABLED'
ORDER BY k.position";

        // What a new table doesn't get (OracleTableCopySql.NotMade). A NOT NULL is a check constraint too, and an index can belong to a key.
        private const string ExtrasQuery = @"
SELECT constraint_type, constraint_name
FROM sys.all_constraints
WHERE owner = :owner_name AND table_name = :object_name AND (constraint_type IN ('U', 'R', 'C') OR constraint_type = 'P' AND status = 'DISABLED')
  AND NOT (constraint_type = 'C' AND search_condition_vc IS NOT NULL AND REGEXP_LIKE(search_condition_vc, '^""[^""]+"" IS NOT NULL$'))
UNION ALL
SELECT 'I', i.index_name
FROM sys.all_indexes i
WHERE i.table_owner = :owner_name AND i.table_name = :object_name AND i.index_type NOT IN ('LOB', 'IOT - TOP')
  AND NOT EXISTS (SELECT 1 FROM sys.all_constraints k WHERE k.owner = :owner_name AND k.table_name = :object_name AND k.constraint_type IN ('P', 'U') AND k.index_name = i.index_name)
UNION ALL
SELECT 'T', trigger_name FROM sys.all_triggers WHERE table_owner = :owner_name AND table_name = :object_name
UNION ALL
SELECT 'E', column_name FROM sys.all_encrypted_columns WHERE owner = :owner_name AND table_name = :object_name
UNION ALL
SELECT 'M', 'comments' FROM sys.dual
WHERE EXISTS (SELECT 1 FROM sys.all_tab_comments WHERE owner = :owner_name AND table_name = :object_name AND comments IS NOT NULL)
   OR EXISTS (SELECT 1 FROM sys.all_col_comments WHERE owner = :owner_name AND table_name = :object_name AND comments IS NOT NULL)
ORDER BY 1, 2";

        // A trigger's text is in ALL_SOURCE only for its owner and for administrators; for others it counts as an ordinary one.
        private const string TriggersQuery = @"
SELECT t.trigger_name,
       (SELECT COUNT(*) FROM sys.all_source s WHERE s.owner = t.owner AND s.name = t.trigger_name AND s.type = 'TRIGGER' AND UPPER(s.text) LIKE '%AUTONOMOUS_TRANSACTION%')
FROM sys.all_triggers t
WHERE t.table_owner = :owner_name AND t.table_name = :object_name AND t.status = 'ENABLED' AND t.triggering_event LIKE '%INSERT%'
ORDER BY t.trigger_name";

        // The columns whose values foreign keys point to. Only those of tables that the user can see.
        private const string ReferencedQuery = @"
SELECT DISTINCT k.column_name
FROM sys.all_cons_columns k
WHERE k.owner = :owner_name AND k.table_name = :object_name
  AND k.constraint_name IN (SELECT f.r_constraint_name FROM sys.all_constraints f WHERE f.r_owner = :owner_name AND f.constraint_type = 'R')";

        internal static async Task<OracleCopyTable> ReadSourceAsync(OracleGuardedTransaction transaction, OracleSession session, string schema, string table, bool withKey, bool withExtras, CancellationToken ct)
        {
            var read = await ReadAsync(transaction, session, schema, table, ct);
            return read with
            {
                Key = withKey ? await ListAsync(transaction, KeyQuery, schema, table, reader => reader.GetString(0), ct) : [],
                Extras = withExtras ? await ListAsync(transaction, ExtrasQuery, schema, table, reader => new OracleCopyExtraRow { Kind = reader.GetString(0), Name = reader.GetString(1) }, ct) : []
            };
        }

        internal static async Task<OracleCopyTable> ReadTargetAsync(OracleGuardedTransaction transaction, OracleSession session, string schema, string table, CancellationToken ct)
        {
            var read = await ReadAsync(transaction, session, schema, table, ct);
            return read with
            {
                Triggers = await ListAsync(transaction, TriggersQuery, schema, table, reader => new OracleCopyTriggerRow { Name = reader.GetString(0), CommitsItself = reader.GetInt32(1) }, ct),
                // Only asked when it matters (OracleTableCopySql.Append).
                Referenced = read.Columns.Any(column => column.Identity == "ALWAYS") ? await ListAsync(transaction, ReferencedQuery, schema, table, reader => reader.GetString(0), ct) : []
            };
        }

        private static async Task<OracleCopyTable> ReadAsync(OracleGuardedTransaction transaction, OracleSession session, string schema, string table, CancellationToken ct)
        {
            var info = (await ListAsync(transaction, TableQuery, schema, table, reader => new OracleCopyTableRow
            {
                Temporary = reader.GetString(0), External = reader.GetString(1), ReadOnly = Text(reader, 2), MaterializedViews = reader.GetInt32(3), Partitioned = reader.GetString(4),
                Rows = Number(reader, 5), ObjectId = Number(reader, 6), Created = Text(reader, 7)
            }, ct)).SingleOrDefault() ?? throw new Abstractions.DatabaseObjectNotFoundException($"Table {schema}.{table} was not found.");
            var columns = await ListAsync(transaction, ColumnsQuery, schema, table, reader => new OracleCopyColumn(new OracleColumnRow
            {
                ColumnName = reader.GetString(0), DataType = reader.GetString(1), TypeOwner = Text(reader, 2), Precision = (int?)Number(reader, 3), Scale = (int?)Number(reader, 4),
                DataLength = reader.GetInt32(5), CharLength = (int)(Number(reader, 6) ?? 0), CharUsed = Text(reader, 7), Nullable = reader.GetString(8), IsVirtual = Text(reader, 9),
                DefaultLength = (int?)Number(reader, 10), Collation = Text(reader, 11), IdentityType = Text(reader, 12)
            }, Text(reader, 16), Text(reader, 14) == "YES", Text(reader, 15) == "YES", Text(reader, 13)), ct);
            return new OracleCopyTable(schema, table, info, columns, session);
        }

        internal static Task<List<T>> ListAsync<T>(OracleGuardedTransaction transaction, string sql, string schema, string table, Func<OracleDataReader, T> read, CancellationToken ct)
        {
            var command = transaction.Command(sql, [Name("owner_name", schema), Name("object_name", table)]);
            command.InitialLONGFetchSize = -1;
            return transaction.QueryAsync(command, (_, reader) =>
            {
                var rows = new List<T>();
                while (reader.Read())
                {
                    rows.Add(read(reader));
                }
                return rows;
            }, OracleCommands.TimeoutSeconds, ct);
        }

        internal static OracleParameter Name(string parameter, string name) => new(parameter, OracleDbType.Varchar2) { Value = name };

        private static string? Text(OracleDataReader reader, int i) => reader.IsDBNull(i) ? null : reader.GetString(i);

        private static long? Number(OracleDataReader reader, int i) => reader.IsDBNull(i) ? null : Convert.ToInt64(reader.GetValue(i), CultureInfo.InvariantCulture);
    }
}
