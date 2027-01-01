namespace MDBNavigator.Providers.Oracle
{
    // Which session a connection is, from what every user may ask (SYS_CONTEXT). Sid: free again when the session ends. AuditId: AUDSID,
    // different for each sign-in. Server: the database, its machine, the instance and the container, which together are one server.
    // Charset: the server's character set, whose bytes its errors count places in (OracleErrorPlace); "" when it isn't known.
    internal sealed record OracleSession(long Sid, long AuditId, string Server, string Charset = "")
    {
        // Every character fits into it.
        internal bool IsUnicode => Charset is "AL32UTF8" or "UTF8";

        // Whether the other session is in the same database: also over another instance of a cluster, which has another host and another instance's name. A copy of
        // a whole server has the same database and instance on another host, and isn't.
        internal bool IsSameDatabase(OracleSession other)
        {
            var (here, there) = (Server.Split(' '), other.Server.Split(' '));
            return Server == other.Server
                || (here.Length == 4 && there.Length == 4 && here[0] == there[0] && here[3] == there[3] && here[1] != there[1] && here[2] != there[2]);
        }
    }
}
