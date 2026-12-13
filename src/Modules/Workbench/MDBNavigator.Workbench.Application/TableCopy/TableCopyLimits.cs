namespace MDBNavigator.Workbench.Application.TableCopy
{
    public static class TableCopyLimits
    {
        // Copies running at once on this server, for all users; more wait for a worker. Copies have their own workers, so
        // a long copy never takes a query worker.
        public const int MaxConcurrentCopies = 2;

        // PostgreSQL's identifier limit (63 bytes; the provider checks bytes). Keep in sync with
        // mdb-navigator-ui/src/models/tableCopy/tableCopyLimits.ts.
        public const int NameMaxLength = 63;

        // Shortest time between two TableCopyProgress messages of one copy.
        public const int ProgressIntervalMs = 500;
    }
}
