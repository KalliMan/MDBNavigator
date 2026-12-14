namespace MDBNavigator.Providers.Abstractions.TableImport
{
    // The column types a new table can get from an import. A fixed list, so a type name from a request never becomes SQL text.
    public enum ImportColumnType
    {
        Text,
        Integer,
        BigInt,
        Numeric,
        Boolean,
        Date,
        Timestamp,
        TimestampTz,
        Uuid,
        Jsonb
    }
}
