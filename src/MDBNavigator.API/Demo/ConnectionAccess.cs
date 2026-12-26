using MDBNavigator.Accounts.Demo;
using MDBNavigator.Connections.Application;

namespace MDBNavigator.API.Demo
{
    // Demo guests may only read. The role claim is in the cookie: no database call. Without a request nobody knows who asks, so nobody may
    // write: no such caller exists today, and one that comes later must not write by accident.
    public class ConnectionAccess : IConnectionAccess
    {
        private readonly IHttpContextAccessor _http;

        public ConnectionAccess(IHttpContextAccessor http) => _http = http;

        public bool MayOnlyRead => _http.HttpContext is not { User: { } user } || GuestSessions.IsGuest(user);
    }
}
