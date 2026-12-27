using MDBNavigator.Accounts.Identity;
using MDBNavigator.API.Demo;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;

namespace MDBNavigator.API.Tests
{
    // Who may only read with the connections they open. No container; what follows from it is in FerretDbDemoTests.
    public class ConnectionAccessTests
    {
        private static bool MayOnlyRead(HttpContext? context) => new ConnectionAccess(new HttpContextAccessor { HttpContext = context }).MayOnlyRead;

        private static HttpContext Request(params string[] roles)
            => new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(roles.Select(role => new Claim(ClaimTypes.Role, role)), "test")) };

        [Fact]
        public void A_guest_of_the_demo_may_only_read()
        {
            Assert.True(MayOnlyRead(Request(RoleNames.Guest)));
            Assert.True(MayOnlyRead(Request(RoleNames.Admin, RoleNames.Guest)));
        }

        // Without accounts (Auth:Mode None) nobody has a role.
        [Fact]
        public void Everybody_else_may_write()
        {
            Assert.False(MayOnlyRead(Request()));
            Assert.False(MayOnlyRead(Request(RoleNames.Admin)));
            Assert.False(MayOnlyRead(new DefaultHttpContext()));
        }

        [Fact]
        public void Without_a_request_nobody_may_write() => Assert.True(MayOnlyRead(null));
    }
}
