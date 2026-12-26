using System.Data.Common;

namespace MDBNavigator.Providers.MongoDb
{
    // What is wrong with a command's text, found before anything is sent to the server. The message is for the user, complete.
    // A DbException, as a SQL server's syntax error is: the run ends as failed, with the place marked. The log then names only the type,
    // for the message can quote the text, and the text can hold data.
    internal sealed class MongoScriptException : DbException
    {
        internal MongoScriptException(string message, int? offset, bool isRefusal = false) : base(message)
        {
            Offset = offset;
            IsRefusal = isRefusal;
        }

        // A 0-based index into the whole script, in UTF-16 code units; null when it is about the script as a whole.
        internal int? Offset { get; }

        // Something the app keeps from everyone on purpose (server-side JavaScript, the server's administration), and not a mistake or
        // something that is only missing. The public demo counts it against a guest.
        internal bool IsRefusal { get; }
    }
}
