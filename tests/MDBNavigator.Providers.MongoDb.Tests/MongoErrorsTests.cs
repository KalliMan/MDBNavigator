using MDBNavigator.Providers.Abstractions;
using MongoDB.Driver;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Servers;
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

        // Both name the server's address in their own text.
        [Fact]
        public void A_connection_that_is_not_to_be_had_is_said_without_an_address()
        {
            var server = new ServerId(new ClusterId(), new DnsEndPoint("db.internal.example", 27017));

            Assert.Equal(MongoErrors.ConnectionLost, MongoErrors.From(new MongoConnectionException(new ConnectionId(server), "db.internal.example:27017"))?.Message);
            Assert.Equal(MongoErrors.TooBusy, MongoErrors.From(new MongoWaitQueueFullException("The wait queue for db.internal.example:27017 is full."))?.Message);
        }

        [Fact]
        public void A_cancelled_call_stays_what_it_is() => Assert.Null(MongoErrors.From(new OperationCanceledException()));

        [Theory]
        [InlineData(13, DatabaseErrorKind.PermissionDenied)]
        [InlineData(18, DatabaseErrorKind.PermissionDenied)]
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
