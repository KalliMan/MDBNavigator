namespace MDBNavigator.Providers.Abstractions.ObjectConversion
{
    // How an object is created (roadmap 2.12).
    // Scripts: run one after another, up to the first that fails.
    // OldGoneAfter: from the script with this index on, the old object can be gone when one fails. OldDefinition then makes it again.
    // Note: for the report, such as that permissions on the old object are gone.
    public sealed record CreateSteps(IReadOnlyList<string> Scripts, int? OldGoneAfter = null, string? OldDefinition = null, string? Note = null)
    {
        // For an object that is dropped and made anew. One that is altered or replaced in place keeps its permissions.
        public const string PermissionsGone = "Permissions given on the old object are gone.";
    }
}
