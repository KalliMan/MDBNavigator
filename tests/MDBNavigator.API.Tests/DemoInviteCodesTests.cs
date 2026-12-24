using MDBNavigator.Accounts.Demo;

namespace MDBNavigator.API.Tests
{
    // The public invite code (DemoOptions.PublicInviteCode): no server needed.
    public class DemoInviteCodesTests
    {
        private const string Secret = "secret-invite-code-0123";
        private const string Website = "website-invite-code-0123";

        private static DemoOptions Options(string websiteCode, bool isPublic) => new()
        {
            InviteCodes =
            [
                new() { Name = "CV", Code = Secret },
                new() { Name = "Website", Code = websiteCode, Public = isPublic },
            ],
        };

        [Fact]
        public void The_code_marked_public_is_the_public_one()
        {
            Assert.Equal(Website, Options(Website, isPublic: true).PublicInviteCode);
        }

        [Fact]
        public void Without_a_mark_every_code_stays_secret()
        {
            Assert.Null(Options(Website, isPublic: false).PublicInviteCode);
        }

        // How the owner closes the demo to visitors without a link: null, not an empty code, and never another entry's.
        [Fact]
        public void A_blank_public_code_makes_the_demo_by_invitation_only()
        {
            var demo = Options("", isPublic: true);

            Assert.Null(demo.PublicInviteCode);
            Assert.Null(demo.FindInviteCode(""));
            Assert.Equal("CV", demo.FindInviteCode(Secret)?.Name);
        }
    }
}
