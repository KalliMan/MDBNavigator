using MDBNavigator.Providers.Abstractions;
using System.Security.Authentication;

namespace MDBNavigator.Providers.PostgreSQL.Tests
{
    public class ServerCertificateExceptionTests
    {
        private const string Advice = "Advice.";

        [Fact]
        public void A_wrong_name_says_for_which_name_it_isnt()
        {
            var error = ServerCertificateException.For("db.example.com", true, [], Advice);

            Assert.Equal("The server's certificate isn't for \"db.example.com\". Advice.", error.Message);
        }

        [Fact]
        public void An_unknown_authority_names_the_problems()
        {
            var error = ServerCertificateException.For("db.example.com", false, ["PartialChain", "UntrustedRoot"], Advice);

            Assert.Equal("The server's certificate isn't from an authority this server trusts (PartialChain, UntrustedRoot); an administrator can add the authority. Advice.", error.Message);
        }

        [Fact]
        public void An_expired_certificate_says_so_and_is_not_an_unknown_authority()
        {
            var error = ServerCertificateException.For("db.example.com", false, ["NotTimeValid"], Advice);

            Assert.Equal("The server's certificate has expired or isn't valid yet. Advice.", error.Message);
        }

        [Fact]
        public void Every_sentence_that_applies_comes_in_order_before_the_advice()
        {
            var error = ServerCertificateException.For("db.example.com", true, ["PartialChain", "NotTimeValid"], Advice);

            Assert.Equal(
                "The server's certificate isn't for \"db.example.com\". The server's certificate has expired or isn't valid yet. "
                + "The server's certificate isn't from an authority this server trusts (PartialChain); an administrator can add the authority. Advice.",
                error.Message);
        }

        [Fact]
        public void Without_a_name_or_a_problem_there_was_no_certificate_to_check()
        {
            var error = ServerCertificateException.For("db.example.com", false, [], Advice);

            Assert.Equal("The server sent no certificate that can be checked. Advice.", error.Message);
        }

        [Fact]
        public void It_always_has_an_inner_exception_so_the_host_stays_out_of_the_log()
        {
            Assert.IsType<AuthenticationException>(new ServerCertificateException("x").InnerException);
            Assert.IsType<AuthenticationException>(ServerCertificateException.For("h", true, [], Advice).InnerException);
        }
    }
}
