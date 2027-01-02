using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Workbench.Application.TableCopy
{
    public static class TableCopyLimits
    {
        // Copies running at once on this server, for all users; more wait for a worker. Copies have their own workers, so
        // a long copy never takes a query worker.
        public const int MaxConcurrentCopies = 2;

        // The longest name any server type takes, for a target whose type isn't known. Keep in sync with
        // mdb-navigator-ui/src/models/tableCopy/tableCopyLimits.ts.
        public const int NameMaxLength = 128;

        // PostgreSQL's identifier limit is 63 bytes (the provider checks bytes), MySQL's and MariaDB's 64 characters, SQL Server's
        // 128 characters, Oracle's 128 bytes (again the provider's to check). SQLite has none and gets SQL Server's. The UI has the same numbers in sqlDialect.ts.
        public static int NameMaxLengthOf(ServerType? serverType) => serverType switch
        {
            ServerType.PostgreSQL => 63,
            ServerType.MySQL => 64,
            _ => NameMaxLength
        };

        // Shortest time between two TableCopyProgress messages of one copy.
        public const int ProgressIntervalMs = 500;

        // Tables of one batch. Keep in sync with mdb-navigator-ui/src/models/tableCopy/tableCopyLimits.ts.
        public const int MaxTablesPerBatch = 200;

        // A batch's review starts no further table after this long and answers with what it has; the browser gives up after 60
        // seconds and asks for the rest by itself.
        public const int ReviewBatchMs = 15_000;
    }
}
