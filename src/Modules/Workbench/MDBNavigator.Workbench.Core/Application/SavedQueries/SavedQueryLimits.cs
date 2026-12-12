namespace MDBNavigator.Workbench.Application.SavedQueries
{
    // Limits for saved queries, shared by the validator and the EF mapping (column lengths).
    // Kept in step with savedQueryLimits.ts in the UI.
    public static class SavedQueryLimits
    {
        // Caps what one account can store on a public instance.
        public const int MaxPerUser = 200;

        public const int NameMaxLength = 100;
        // Generous for a script; caps what one row can store.
        public const int TextMaxLength = 100_000;
        // How much of the text the list shows.
        public const int PreviewLength = 200;
    }
}
