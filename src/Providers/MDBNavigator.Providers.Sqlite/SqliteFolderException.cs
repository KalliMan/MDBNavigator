using System.Data.Common;

namespace MDBNavigator.Providers.Sqlite
{
    // The folder was there when the app started and can't be read now (a disk that is gone, rights that changed). A DbException, as
    // an unreachable server's error is: the API answers 400 with the message. It has no inner exception, because
    // ConnectionOpener would add that one's text, which names the path.
    internal sealed class SqliteFolderException : DbException
    {
        public SqliteFolderException() : base("The server's folder for SQLite files can't be read. Ask the administrator of this server.") { }
    }
}
