using Dapper;
using Microsoft.Data.SqlClient;

namespace MDBNavigator.Providers.SqlServer
{
    // What the database says about a table that an import or a copy wants to make.
    internal sealed record SqlServerNewTable(bool HasSchema, bool IsTaken, bool HasDatabaseTriggers)
    {
        // Any kind of object blocks the name. A trigger of the database can run when the table is made.
        private const string Sql = @"
SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.schemas WHERE name = @schema) THEN 1 ELSE 0 END AS bit) AS HasSchema,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id WHERE s.name = @schema AND o.name = @table) THEN 1 ELSE 0 END AS bit) AS IsTaken,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.triggers WHERE parent_class = 0 AND is_disabled = 0) THEN 1 ELSE 0 END AS bit) AS HasDatabaseTriggers;";

        internal static async Task<SqlServerNewTable> ReadAsync(SqlConnection connection, string schema, string table, CancellationToken ct)
        {
            var (hasSchema, isTaken, hasTriggers) = await connection.QuerySingleAsync<(bool, bool, bool)>(SqlServerCommands.Command(Sql, new { schema, table }, ct));
            return new SqlServerNewTable(hasSchema, isTaken, hasTriggers);
        }

        // Two of the names that are the same name in this database, or null. Whether Name and name are the same is for the
        // database to say. names: at least one, and no more than a table can have columns (each is a parameter).
        internal static async Task<(string One, string Other)?> SameNamesAsync(SqlConnection connection, IReadOnlyList<string> names, CancellationToken ct)
        {
            var parameters = new DynamicParameters();
            for (var i = 0; i < names.Count; i++)
            {
                parameters.Add($"p{i}", names[i]);
            }
            var (one, other) = await connection.QueryFirstOrDefaultAsync<(string?, string?)>(SqlServerCommands.Command(
                "SELECT MIN(x COLLATE Latin1_General_BIN2), MAX(x COLLATE Latin1_General_BIN2) FROM (VALUES "
                + $"{string.Join(", ", names.Select((_, i) => $"(@p{i})"))}) AS names (x) GROUP BY x COLLATE CATALOG_DEFAULT HAVING COUNT(*) > 1;", parameters, ct));
            return one is null ? null : (one, other!);
        }
    }
}
