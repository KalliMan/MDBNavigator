using System.Data.Common;

namespace MDBNavigator.Providers.Sqlite
{
    // Too many SQLite runs are working and waiting already (SqliteWorkPlaces). A DbException, so the run fails with this message.
    internal sealed class SqliteNoPlaceException : DbException
    {
        public SqliteNoPlaceException(int limit)
            : base($"This server is busy with SQLite queries: {limit} of them may run and {limit} more may wait (Sqlite:MaxConcurrentQueries). Try again in a moment.") { }
    }
}
