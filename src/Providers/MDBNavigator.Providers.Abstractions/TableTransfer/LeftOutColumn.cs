namespace MDBNavigator.Providers.Abstractions.TableTransfer
{
    // A column of the source whose values can't be read as any shared type, so it isn't copied. Reason: a clause without a full
    // stop, after "Not copied: ".
    public sealed record LeftOutColumn(string Name, string SourceType, string Reason, bool IsInKey);
}
