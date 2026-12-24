namespace MDBNavigator.Providers.Sqlite
{
    public class SqliteOptions
    {
        public const string SectionName = "Sqlite";

        // The folder on the server whose SQLite files the users may open. Empty: SQLite isn't offered at all. A relative path is
        // taken from the app's folder, as the app's own database's is.
        public string? Folder { get; set; }

        public bool Enabled => !string.IsNullOrWhiteSpace(Folder);
    }
}
