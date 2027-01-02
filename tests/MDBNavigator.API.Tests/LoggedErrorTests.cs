using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Oracle;
using MDBNavigator.Providers.MongoDb;
using MDBNavigator.SharedKernel.Errors;
using Npgsql;
using System.ComponentModel;
using System.Net.Sockets;

namespace MDBNavigator.API.Tests
{
    // What the log says about an error: never a text that could hold a row's value. Pure, no server; that the app uses it
    // everywhere is in LogTests and SqlServerLogTests.
    public class LoggedErrorTests
    {
        [Fact]
        public void A_database_error_is_its_kind_and_number()
        {
            Assert.Equal("PostgresException 22P02", LoggedError.Summary(new PostgresException("invalid input syntax for type integer: \"secret\"", "ERROR", "ERROR", "22P02")));
            Assert.Equal("NpgsqlException < IOException", LoggedError.Summary(new NpgsqlException("secret", new IOException("secret"))));
        }

        // The provider's own exception (MongoDatabaseException): its message quotes the server's, so only the number is logged.
        [Fact]
        public void A_MongoDB_error_is_its_kind_and_number()
        {
            Assert.Equal("MongoDatabaseException 11000", LoggedError.Summary(new MongoDatabaseException("E11000 duplicate key error ... dup key: { email: \"secret\" }", 11000, "DuplicateKey")));
            // No answer from a server.
            Assert.Equal("MongoDatabaseException < SocketException ConnectionRefused",
                LoggedError.Summary(new MongoDatabaseException("Failed to connect to secret:27017", inner: new SocketException((int)SocketError.ConnectionRefused))));
        }

        // A mistake in a command's text: the message quotes the text, which can hold data.
        [Fact]
        public void A_mistake_in_a_MongoDB_command_is_its_kind_alone()
            => Assert.Equal("MongoScriptException", LoggedError.Summary(MongoScript.Read("db.people.find({ email: secret })").Failure!.Error));

        [Fact]
        public void Only_the_apps_own_text_is_logged()
        {
            Assert.Equal("InvalidScriptException: The source is a graph table.", LoggedError.Summary(new InvalidScriptException("The source is a graph table.")));
            // It may repeat the other one's.
            Assert.Equal("InvalidScriptException < OverflowException", LoggedError.Summary(new InvalidScriptException("A value doesn't fit: secret", new OverflowException("secret"))));
            Assert.Equal("FormatException", LoggedError.Summary(new FormatException("The input string 'secret' was not in a correct format.")));
        }

        [Fact]
        public void A_refused_certificate_is_its_kind_without_the_host()
        {
            var error = ServerCertificateException.For("db.secret.example", true, [], "Advice.");

            Assert.Contains("db.secret.example", error.Message);
            Assert.Equal("ServerCertificateException < AuthenticationException", LoggedError.Summary(error));
        }

        [Fact]
        public void A_failed_Oracle_connect_is_its_number_without_the_host()
        {
            Assert.Equal("OracleDatabaseException 12170", LoggedError.Summary(new OracleDatabaseException("No answer from db.secret.example:1521.", 12170)));
            Assert.Equal("OracleDatabaseException", LoggedError.Summary(new OracleDatabaseException("db.secret.example:2484 doesn't answer with TLS.", 0)));
        }

        [Fact]
        public void A_network_error_is_its_kind_and_code()
        {
            // So a refused port, an unknown host and a timeout can be told apart; the messages (host names) stay out.
            Assert.Equal("SocketException ConnectionRefused", LoggedError.Summary(new SocketException((int)SocketError.ConnectionRefused)));
            Assert.Equal("SocketException HostNotFound", LoggedError.Summary(new SocketException((int)SocketError.HostNotFound)));
            Assert.Equal("Win32Exception 5", LoggedError.Summary(new Win32Exception(5, "secret")));
            Assert.Equal("IOException < SocketException TimedOut", LoggedError.Summary(new IOException("secret", new SocketException((int)SocketError.TimedOut))));
        }

        [Fact]
        public void An_aggregate_names_every_inner_error()
        {
            var error = new AggregateException("secret", new SocketException((int)SocketError.ConnectionRefused), new TimeoutException("secret"), new FormatException("secret"));

            Assert.Equal("AggregateException < (SocketException ConnectionRefused, TimeoutException, FormatException)", LoggedError.Summary(error));
            Assert.Equal("AggregateException < FormatException", LoggedError.Summary(new AggregateException("secret", new FormatException("secret"))));
            var details = LoggedError.Details(error);
            Assert.Contains("System.Net.Sockets.SocketException", details);
            Assert.Contains("System.TimeoutException", details);
            Assert.DoesNotContain("secret", details);
        }

        [Fact]
        public void The_details_say_where_it_happened()
        {
            static void Fail() => throw new FormatException("secret");
            var error = Assert.Throws<InvalidOperationException>(() =>
            {
                try
                {
                    Fail();
                }
                catch (FormatException ex)
                {
                    throw new InvalidOperationException("secret", ex);
                }
            });

            var details = LoggedError.Details(error);

            Assert.StartsWith("InvalidOperationException < FormatException", details);
            Assert.Contains(nameof(The_details_say_where_it_happened), details);
            Assert.DoesNotContain("secret", details);
        }
    }
}
