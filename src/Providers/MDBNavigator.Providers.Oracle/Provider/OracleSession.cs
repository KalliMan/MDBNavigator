namespace MDBNavigator.Providers.Oracle
{
    // Which session a connection is, from what every user may ask (SYS_CONTEXT). Sid: free again when the session ends. AuditId: AUDSID,
    // different for each sign-in. Server: the database, its machine, the instance and the container, which together are one server.
    // Charset: the server's character set, whose bytes its errors count places in (OracleErrorPlace); "" when it isn't known.
    internal sealed record OracleSession(long Sid, long AuditId, string Server, string Charset = "");
}
