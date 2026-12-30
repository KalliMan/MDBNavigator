namespace MDBNavigator.Providers.Abstractions.ObjectConversion
{
    // WhyNotReplace: null when it can be replaced.
    public sealed record ExistingObject(string Kind, string? WhyNotReplace);

    // Problem: why nothing can be made under this name at all (too long, FerretDB has no views). WhyNotCreate: a script can be written, but
    // this connection can't run it (read-only).
    public sealed record ObjectTarget(string? Problem, string? WhyNotCreate, ExistingObject? Existing, INewObjectScripts Scripts);
}
