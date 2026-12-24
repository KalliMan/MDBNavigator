using System.Data.Common;

namespace MDBNavigator.Providers.Sqlite
{
    // A file that was opened as one that doesn't change (SqliteFileConnection, immutable) did change while a query read it. SQLite
    // can't notice: it takes no lock on such a file. A DbException, so the run fails with this message.
    internal sealed class SqliteFileChangedException : DbException
    {
        public SqliteFileChangedException()
            : base("Another program changed the file while the query was reading it, so the rows shown can be wrong or incomplete. Run it again.") { }
    }
}
