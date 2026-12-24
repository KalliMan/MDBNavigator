namespace MDBNavigator.Providers.Sqlite
{
    public class SqliteOptions
    {
        public const string SectionName = "Sqlite";

        // The folder on the server whose SQLite files the users may open. Empty: SQLite isn't offered at all. A relative path is
        // taken from the app's folder, as the app's own database's is.
        public string? Folder { get; set; }

        // How many SQLite queries run at once, for all users together: each keeps one core of the app's own server busy. A run over
        // it waits, and the user is told.
        public int MaxConcurrentQueries { get; set; } = 2;

        // The longest text or blob a query may make or read. SQLite's own default is 1 GB.
        public int MaxValueBytes { get; set; } = 10_000_000;

        // The memory that all running SQLite queries may take together. Sorting, grouping and temporary tables count: none of them
        // may use the disk (SqliteFileConnection). A query that needs more is stopped.
        public long MaxMemoryBytes { get; set; } = 256 * 1024 * 1024;

        // Whether the users may change the files. Off: every file is opened read-only.
        public bool AllowWrites { get; set; }

        public bool Enabled => !string.IsNullOrWhiteSpace(Folder);

        // A number that would switch a limit off, or refuse every query, stops the app at startup.
        internal void Validate()
        {
            Check(nameof(MaxConcurrentQueries), MaxConcurrentQueries, 1, 1000);
            Check(nameof(MaxValueBytes), MaxValueBytes, 1000, 1_000_000_000);
            Check(nameof(MaxMemoryBytes), MaxMemoryBytes, 16 * 1024 * 1024, 1L << 40);
        }

        private static void Check(string name, long value, long min, long max)
        {
            if (value < min || value > max)
            {
                throw new InvalidOperationException($"{SectionName}:{name} is {value}; it must be from {min} to {max}.");
            }
        }
    }
}
