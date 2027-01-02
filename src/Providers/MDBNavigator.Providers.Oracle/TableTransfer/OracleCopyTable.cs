using Oracle.ManagedDataAccess.Client;

namespace MDBNavigator.Providers.Oracle
{
    // How a copy reads a value and gives it to the other server (OracleTableCopySql.Read, OracleRowWriter).
    internal enum OracleCopyForm
    {
        // NUMBER and FLOAT.
        Number,
        BinaryFloat,
        BinaryDouble,
        Boolean,
        Date,
        Timestamp,
        TimestampTz,
        TimestampLtz,
        DayInterval,
        YearInterval,
        // CHAR, VARCHAR2, NCHAR, NVARCHAR2.
        Text,
        // CLOB, NCLOB.
        LargeText,
        Long,
        Json,
        Raw,
        LargeBinary,
        LongRaw
    }

    // What a copy knows of a column besides its type.
    internal sealed class OracleCopyColumn
    {
        internal OracleCopyColumn(OracleColumnRow row, string? definition = null, bool isDefaultOnNull = false, bool isInvisible = false, string? identityOptions = null)
        {
            Edit = new OracleEditColumn(row, null);
            DataType = row.DataType;
            HasTypeOwner = row.TypeOwner is not null;
            CharLength = row.CharLength;
            CountsCharacters = row.CharUsed == "C";
            Collation = row.Collation is null or "" or "USING_NLS_COMP" ? null : row.Collation;
            Identity = row.IdentityType;
            IdentityOptions = identityOptions;
            IsDefaultOnNull = isDefaultOnNull;
            IsInvisible = isInvisible;
            Definition = definition?.Trim() is { Length: > 0 } text && !text.Equals("NULL", StringComparison.OrdinalIgnoreCase) ? text : null;
            Form = row.TypeOwner is not null ? null : Edit.Kind switch
            {
                OracleEditKind.Number => OracleCopyForm.Number,
                OracleEditKind.BinaryFloat => OracleCopyForm.BinaryFloat,
                OracleEditKind.BinaryDouble => OracleCopyForm.BinaryDouble,
                OracleEditKind.Boolean => OracleCopyForm.Boolean,
                OracleEditKind.Date => OracleCopyForm.Date,
                OracleEditKind.Timestamp => OracleCopyForm.Timestamp,
                OracleEditKind.TimestampTz => OracleCopyForm.TimestampTz,
                OracleEditKind.TimestampLtz => OracleCopyForm.TimestampLtz,
                OracleEditKind.DayInterval => OracleCopyForm.DayInterval,
                OracleEditKind.YearInterval => OracleCopyForm.YearInterval,
                OracleEditKind.Text => OracleCopyForm.Text,
                OracleEditKind.LargeText => OracleCopyForm.LargeText,
                OracleEditKind.Json => OracleCopyForm.Json,
                OracleEditKind.Raw => OracleCopyForm.Raw,
                OracleEditKind.LargeBinary => row.DataType == "BLOB" ? OracleCopyForm.LargeBinary : OracleCopyForm.LongRaw,
                _ => row.DataType == "LONG" ? OracleCopyForm.Long : null
            };
        }

        internal OracleEditColumn Edit { get; }
        internal string Name => Edit.Name;
        internal string Written => Edit.Written;
        internal string DataType { get; }
        // A type of somebody's, or XMLTYPE.
        internal bool HasTypeOwner { get; }
        internal int CharLength { get; }
        internal bool CountsCharacters { get; }
        // Null: the one every column has.
        internal string? Collation { get; }
        internal bool IsVirtual => Edit.IsVirtual;
        internal bool IsNullable => Edit.Column.IsNullable;
        // ALWAYS or BY DEFAULT; null for a column that is none.
        internal string? Identity { get; }
        // As ALL_TAB_IDENTITY_COLS has them: "START WITH: 1, INCREMENT BY: 1, ...".
        internal string? IdentityOptions { get; }
        // DEFAULT ON NULL: the server takes the default instead of a NULL.
        internal bool IsDefaultOnNull { get; }
        internal bool IsInvisible { get; }
        // The default's or the virtual column's expression. Null for none. An identity's is its sequence.
        internal string? Definition { get; }
        // Null: of a type that isn't copied.
        internal OracleCopyForm? Form { get; }
    }

    // ALL_TABLES and the table's own row of ALL_OBJECTS. YES, NO; Temporary: Y, N.
    internal sealed class OracleCopyTableRow
    {
        public string Temporary { get; init; } = "";
        public string External { get; init; } = "";
        public string? ReadOnly { get; init; }
        public int MaterializedViews { get; init; }
        public string Partitioned { get; init; } = "";
        // An estimate; null when the table was never analyzed.
        public long? Rows { get; init; }
        public long? ObjectId { get; init; }
        public string? Created { get; init; }
    }

    // Kind: a letter of OracleCopyCatalog's query.
    internal sealed class OracleCopyExtraRow
    {
        public string Kind { get; init; } = "";
        public string Name { get; init; } = "";
    }

    // An enabled one that runs for an insert. CommitsItself: its text asks for a transaction of its own.
    internal sealed class OracleCopyTriggerRow
    {
        public string Name { get; init; } = "";
        public int CommitsItself { get; init; }
    }

    internal sealed record OracleCopyTable(string Schema, string Name, OracleCopyTableRow Info, IReadOnlyList<OracleCopyColumn> Columns, OracleSession Session)
    {
        internal string WithSchema => $"{OracleIdentifier.Write(Schema)}.{OracleIdentifier.Write(Name)}";

        // The primary key's columns, in its order. Only of a source.
        internal IReadOnlyList<string> Key { get; init; } = [];
        // Only of a source for a new table.
        internal IReadOnlyList<OracleCopyExtraRow> Extras { get; init; } = [];
        // Only of a target.
        internal IReadOnlyList<OracleCopyTriggerRow> Triggers { get; init; } = [];
        // The columns that foreign keys point to. Only of a target that numbers a column itself.
        internal IReadOnlyList<string> Referenced { get; init; } = [];

        internal bool IsSameTable(OracleCopyTable other)
            => Session.IsSameDatabase(other.Session) && Schema == other.Schema && Name == other.Name && Info.ObjectId == other.Info.ObjectId && Info.Created == other.Info.Created;

        // Why rows can't be added or deleted, as a clause after the table's name; null when they can.
        internal string? WriteProblem => Info.Temporary == "Y" ? "is a temporary table: each session sees only its own rows in it"
            : Info.External == "YES" ? "is an external table: its rows are in a file outside the database"
            : Info.MaterializedViews > 0 ? "is a materialized view: Oracle fills it from its query"
            : Info.ReadOnly == "YES" ? "is switched to read-only (ALTER TABLE ... READ ONLY)"
            : null;
    }

    // One column of a copy or an import as OracleRowWriter writes it. Type: the parameter's, whose character set must be the column's. Value: the SQL, with :p for
    // the parameter and :z for a second one (the time zone). Large: its value can be long, which Oracle takes only after all others, and an empty one is written
    // as EmptyValue, because every empty parameter is NULL to Oracle. InServerSet: a text that goes through the server's own character set. Json: into a column of the
    // type JSON.
    internal sealed record OracleWrite(string Column, string Written, OracleDbType Type, string Value = ":p", bool IsLarge = false, string? EmptyValue = null, bool InServerSet = false, bool IsJson = false)
    {
        // Where its parameter stands in the statement. Large ones last: a server refuses other long parameters after one (ORA-24816). Of those JSON first: the server
        // takes what was sent for the first large parameter for the first JSON column, wherever that one is. So a CLOB in front of it got the JSON's text and the JSON
        // the CLOB's, without an error when both were JSON (tried on 23, with values of more than 32,767 bytes).
        internal int Place => !IsLarge ? 0 : IsJson ? 1 : 2;

        // The places of the writes in the statement.
        internal static int[] InOrder(IReadOnlyList<OracleWrite> writes) => Enumerable.Range(0, writes.Count).OrderBy(i => writes[i].Place).ToArray();

        internal const string Zoned = "FROM_TZ(CAST(:p AS TIMESTAMP(9)), '+00:00') AT TIME ZONE CAST(:z AS VARCHAR2(64))";
        internal bool HasZone => ReferenceEquals(Value, Zoned) || Value == Zoned;
    }

    // A moment and its time zone, for a write with a zone.
    internal sealed record OracleZoned(object Utc, string Zone);
}
