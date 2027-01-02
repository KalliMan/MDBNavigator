namespace MDBNavigator.Providers.Oracle
{
    // A column's type as Oracle writes it in a CREATE TABLE, put together from ALL_TAB_COLS.
    internal static class OracleTypeText
    {
        internal static string Of(OracleColumnRow column) => column.DataType switch
        {
            "NUMBER" => (column.Precision, column.Scale) switch
            {
                (null, null) => "NUMBER",
                (null, 0) => "NUMBER(*,0)",
                (null, { } scale) => $"NUMBER(*,{scale})",
                ({ } precision, null or 0) => $"NUMBER({precision})",
                ({ } precision, { } scale) => $"NUMBER({precision},{scale})"
            },
            "FLOAT" => $"FLOAT({column.Precision})",
            // Characters or bytes: which of the two decides how much text fits.
            "VARCHAR2" or "CHAR" => $"{column.DataType}({column.CharLength} {(column.CharUsed == "C" ? "CHAR" : "BYTE")})",
            "NVARCHAR2" or "NCHAR" => $"{column.DataType}({column.CharLength})",
            "RAW" => $"RAW({column.DataLength})",
            // TIMESTAMP(6), INTERVAL DAY(3) TO SECOND(4), DATE, CLOB, ...: whole in the catalog. A type of somebody's has an owner,
            // also XMLTYPE, whose owner is no schema.
            _ => column.TypeOwner is null or "PUBLIC" or "SYS" or "MDSYS" ? column.DataType : $"{column.TypeOwner}.{column.DataType}"
        };
    }

    internal sealed class OracleColumnRow
    {
        // Only for autocomplete and the diagram, which read the columns of many tables.
        public string TableName { get; init; } = "";
        public string ColumnName { get; init; } = "";
        public string DataType { get; init; } = "";
        public string? TypeOwner { get; init; }
        public int? Precision { get; init; }
        public int? Scale { get; init; }
        public int DataLength { get; init; }
        public int CharLength { get; init; }
        public string? CharUsed { get; init; }
        public string Nullable { get; init; } = "";
        // Only for Edit Data. IdentityType: ALWAYS or BY DEFAULT, null for a column that is none. IsVirtual: YES, NO.
        public string? IdentityType { get; init; }
        public string? IsVirtual { get; init; }
        public int? DefaultLength { get; init; }
        public string? Collation { get; init; }
    }
}
