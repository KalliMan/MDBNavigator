using MDBNavigator.Providers.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Servers;
using System.Diagnostics;
using System.Net;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    public class MongoErrorsTests
    {
        [Theory]
        [InlineData("not authorized on smoke to execute command { find: \"films\", lsid: { id: UUID(\"f7e1\") }, $db: \"smoke\" }", "Unauthorized",
            "not authorized on smoke to execute command find (Unauthorized).")]
        [InlineData("Command listDatabases requires authentication.", "Unauthorized", "Command listDatabases requires authentication (Unauthorized).")]
        [InlineData("canceling statement due to statement timeout", null, "canceling statement due to statement timeout")]
        public void A_server_error_has_its_code_name_and_not_the_whole_command(string message, string? codeName, string expected)
            => Assert.Equal(expected, MongoErrors.Describe(message, codeName));

        // Its text lists the driver's whole state, with the server's address.
        [Fact]
        public void A_time_out_of_the_driver_is_a_lost_connection()
            => Assert.Equal(MongoErrors.ConnectionLost, MongoErrors.From(new TimeoutException("A timeout occurred after 5000ms selecting a server ..."))?.Message);

        private const string Address = "10.1.2.3:27017";
        private static readonly ConnectionId Connection = new(new ServerId(new ClusterId(), new DnsEndPoint("10.1.2.3", 27017)));

        // Everything the driver can throw while a command runs, each with the server's address in its text, and what the user reads.
        public static TheoryData<string, Exception> DriverErrors => new()
        {
            { MongoErrors.ConnectionLost, new MongoConnectionException(Connection, Address) },
            { MongoErrors.ConnectionLost, new MongoConnectionException(Connection, Address, new EndOfStreamException(Address)) },
            { MongoErrors.ConnectionLost, new MongoConnectionException(Connection, Address, new IOException(Address)) },
            { MongoErrors.ConnectionLost, new MongoConnectionClosedException(Connection) },
            { MongoErrors.ConnectionLost, new TimeoutException(Address) },
            { MongoErrors.ConnectionLost, new ObjectDisposedException(Address) },
            { MongoErrors.ConnectionLost, new IOException(Address) },
            { MongoErrors.ConnectionLost, new System.Net.Sockets.SocketException(10061, Address) },
            { MongoErrors.ConnectionLost, new System.Security.Authentication.AuthenticationException(Address) },
            { MongoErrors.ConnectionLost, new MongoAuthenticationException(Connection, Address, new MongoConnectionException(Connection, Address)) },
            { MongoErrors.NotProven, new MongoAuthenticationException(Connection, Address) },
            { MongoErrors.TooBusy, new MongoWaitQueueFullException(Address) },
            { MongoErrors.Unreadable, new MongoConnectionException(Connection, Address, new FormatException(Address)) },
            { MongoErrors.Unreadable, new FormatException(Address) },
            { MongoErrors.Unreadable, new BsonSerializationException(Address) },
            { MongoErrors.Unreadable, new EndOfStreamException(Address) },
            { MongoErrors.Unreadable, new InvalidCastException(Address) },
            { MongoErrors.Unreadable, new KeyNotFoundException(Address) },
            { MongoErrors.Unreadable, new InvalidOperationException(Address) },
            { MongoErrors.Unreadable, new ArgumentOutOfRangeException(Address) },
            { MongoErrors.Unreadable, new OverflowException(Address) },
            { "The MongoDB driver reported an error that this app has no words for (MongoInternalException).", new MongoInternalException(Address) },
            { "The MongoDB driver reported an error that this app has no words for (MongoClientException).", new MongoClientException(Address) },
            { "The MongoDB driver reported an error that this app has no words for (MongoConfigurationException).", new MongoConfigurationException(Address) }
        };

        [Theory]
        [MemberData(nameof(DriverErrors))]
        public void An_error_of_the_driver_is_said_in_the_apps_own_words(string expected, Exception exception)
        {
            var error = MongoErrors.From(exception);

            Assert.Equal(expected, error?.Message);
            // ConnectionOpener would append its text.
            Assert.Null(error?.InnerException);
        }

        // What the server says is for its user, as with every other database.
        [Theory]
        [InlineData("{ ok: 0, errmsg: 'no such thing', code: 26, codeName: 'NamespaceNotFound' }", 26, "no such thing (NamespaceNotFound).")]
        [InlineData("{ ok: 0, errmsg: 'no such thing' }", -1, "no such thing")]
        [InlineData("{ ok: 0, code: 26 }", 26, MongoErrors.NoReason)]
        // The driver's own properties throw for these.
        [InlineData("{ ok: 0, errmsg: 5, code: 'x', codeName: [] }", -1, MongoErrors.NoReason)]
        [InlineData("{ ok: 0, errmsg: null, code: null, codeName: null }", -1, MongoErrors.NoReason)]
        public void A_servers_own_words_are_kept(string answer, int code, string expected)
        {
            var command = new MongoCommandException(Connection, Address, new BsonDocument("find", "films"), BsonDocument.Parse(answer));

            Assert.Equal((expected, code), (MongoErrors.From(command)!.Message, MongoErrors.From(command)!.Code));
            Assert.Equal((expected, code), (MongoErrors.From(new MongoAuthenticationException(Connection, Address, command))!.Message, MongoErrors.From(command)!.Code));
        }

        [Fact]
        public void A_servers_endless_words_are_cut()
        {
            var command = new MongoCommandException(Connection, "x", new BsonDocument("find", "films"), new BsonDocument { { "ok", 0 }, { "errmsg", new string('x', 1_000_000) }, { "codeName", "Odd" } });

            Assert.Equal(new string('x', MongoErrors.MaxMessageLength) + "… (Odd).", MongoErrors.From(command)!.Message);
        }

        // What a server that means harm sends: with a copy of the rest for each of them, two megabytes kept a processor core busy for 25 seconds.
        [Fact]
        public void Any_number_of_wrappers_is_taken_off_at_once()
        {
            var clock = Stopwatch.StartNew();

            Assert.Equal("the reason", MongoErrors.Reason(Wrapped(2_000_000, "the reason")));

            Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
        }

        [Fact]
        public void Only_the_beginning_of_an_endless_text_is_read()
        {
            Assert.Equal("the reason", MongoErrors.Describe(Wrapped(50_000, "the reason"), null));

            var text = MongoErrors.Describe(Wrapped(2_000_000, "the reason"), null);
            Assert.DoesNotContain("the reason", text);
            Assert.EndsWith("…", text);
        }

        internal static string Wrapped(int length, string reason)
        {
            const string Wrapper = "Executor error during  :: caused by :: ";
            return string.Concat(Enumerable.Repeat(Wrapper, length / Wrapper.Length)) + reason;
        }

        [Fact]
        public void A_cancelled_call_stays_what_it_is() => Assert.Null(MongoErrors.From(new OperationCanceledException()));

        [Theory]
        [InlineData(13, DatabaseErrorKind.PermissionDenied)]
        // Nobody was kept from anything: the app signs in, not its user.
        [InlineData(18, DatabaseErrorKind.Other)]
        // Nor is a rule of the collection a refusal, or a server that can't take changes.
        [InlineData(121, DatabaseErrorKind.Other)]
        [InlineData(10107, DatabaseErrorKind.Other)]
        [InlineData(292, DatabaseErrorKind.Other)]
        [InlineData(50, DatabaseErrorKind.LimitReached)]
        [InlineData(26, DatabaseErrorKind.Other)]
        [InlineData(0, DatabaseErrorKind.Other)]
        public void The_describer_knows_refusals_from_mistakes(int code, DatabaseErrorKind kind)
        {
            var describer = new MongoErrorDescriber();
            var error = new MongoDatabaseException("text", code);

            Assert.True(describer.Recognises(error));
            Assert.Equal("text", describer.Describe(error));
            Assert.Equal(kind, describer.Classify(error));
        }
    }
}
