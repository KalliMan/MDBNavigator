namespace MDBNavigator.Providers.Abstractions.TableTransfer
{
    // The column types that a table can have on its way from one database type to another. A type is here when at least two of the
    // servers have it with the same meaning; everything else travels as Text. See docs/specs/copy-across-types.md, "The shared types".
    public enum SharedTypeKind
    {
        Boolean, Int16, Int32, Int64, Decimal, Float32, Float64, Text, Binary, Date, Time, DateTime, Instant, Uuid, Json
    }
}
