namespace MDBNavigator.Providers.SqlServer
{
    internal static class SqlServerMasking
    {
        // A part of IsMaskedForLogin with a name of its own for its test: on SQL Server 2022 the column's check always has an answer.
        internal const string MayUnmaskInDatabase = "HAS_PERMS_BY_NAME(QUOTENAME(DB_NAME()), N'DATABASE', N'UNMASK')";

        // 1 when the login sees made-up values in the column c (a row of sys.columns), in one text for everything that asks:
        // the editor would save such a value, a copy would keep it.
        // - UNMASK can be granted and denied on the column, table, schema and database from SQL Server 2022 on, and the check of
        //   the column takes them all into account. Before that it is NULL, and only the database counts. With QUOTENAME around the
        //   names: for one with a dot or a bracket the answer would be no, or NULL as well (tried).
        // - A computed column isn't marked as masked itself, but shows no real value either when it is made from a masked one.
        //   From which ones the catalog doesn't say for sure, so every masked column of the table counts.
        internal const string IsMaskedForLogin = @"CAST(CASE WHEN EXISTS (
           SELECT 1 FROM sys.columns m JOIN sys.tables mt ON mt.object_id = m.object_id JOIN sys.schemas ms ON ms.schema_id = mt.schema_id
           WHERE m.object_id = c.object_id AND m.is_masked = 1 AND (m.column_id = c.column_id OR c.is_computed = 1)
             AND COALESCE(HAS_PERMS_BY_NAME(QUOTENAME(ms.name) + N'.' + QUOTENAME(mt.name), N'OBJECT', N'UNMASK', QUOTENAME(m.name), N'COLUMN'),
                          " + MayUnmaskInDatabase + @", 0) = 0) THEN 1 ELSE 0 END AS bit)";
    }
}
