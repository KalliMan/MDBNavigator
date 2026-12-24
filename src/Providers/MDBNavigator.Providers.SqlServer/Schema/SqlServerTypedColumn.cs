namespace MDBNavigator.Providers.SqlServer
{
    // A column's type as the completion and the diagram read it (SqlServerSchemaReader.TypeColumns). Init
    // properties, so Dapper fills them by name.
    internal abstract class SqlServerTypedColumn
    {
        // null for a CLR type the login may not see, which has no base type.
        public string? TypeName { get; init; }
        public bool IsUserDefinedType { get; init; }
        public short MaxLength { get; init; }
        public byte Precision { get; init; }
        public byte Scale { get; init; }

        // Built-in types as the table's create script writes them, with their length; a type the user made by its name alone,
        // as the tree shows it.
        internal string TypeText
            => TypeName is null ? "unknown type"
                : IsUserDefinedType ? TypeName
                : SqlServerTableScript.TypeText(new SqlServerColumnInfo
                {
                    TypeName = TypeName, MaxLength = MaxLength, Precision = Precision, Scale = Scale
                });
    }
}
