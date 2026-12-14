namespace MDBNavigator.Workbench.Domain
{
    // Limits for saved queries: the entity checks them, the validator gives the user a message, the EF mapping sets the column lengths.
    // Kept in step with savedQueryLimits.ts in the UI.
    public static class SavedQueryLimits
    {
        // Caps what one account can store on a public instance.
        public const int MaxPerUser = 200;

        public const int NameMaxLength = 100;
        // Generous for a script; caps what one row can store.
        public const int TextMaxLength = 100_000;
    }
}
