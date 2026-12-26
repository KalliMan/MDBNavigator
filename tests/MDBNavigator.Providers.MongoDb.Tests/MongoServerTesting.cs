using MDBNavigator.Providers.Abstractions;
using System.Net;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // One after the other: the driver's clients are shared by the whole process (MongoClusters), and these tests count them.
    [CollectionDefinition(Name)]
    public sealed class FakeServerCollection
    {
        public const string Name = "Fake MongoDB servers";
    }

    internal static class MongoServerTesting
    {
        // For every wait of a test. A test that hangs would otherwise hold the whole CI run until that gives up.
        internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

        internal static ConnectionSettings Settings(int port, string? database = null, string userName = "") => new()
        {
            ServerType = ServerType.MongoDB, ServerName = "db", Port = port, UserName = userName, Password = userName.Length == 0 ? "" : "secret", DatabaseName = database
        };

        internal static Task<IDatabaseClient> ConnectAsync(FakeMongoServer server, string? database = null, CancellationToken ct = default)
            => new MongoProvider().ConnectAsync(Settings(server.Port), [IPAddress.Loopback], database, ct).WaitAsync(Limit, CancellationToken.None);

        // For what the app waits for much longer than a test should: a minute of the app's passes in half a second.
        internal sealed class HastyClock : TimeProvider
        {
            private const int Haste = 120;

            public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
                => System.CreateTimer(callback, state, dueTime > TimeSpan.Zero ? dueTime / Haste : dueTime, period);
        }

        // Ends the clients nobody has a hold on, and says how many are left: 0, unless a hold was lost.
        internal static int ClientsInUse()
        {
            MongoClusters.EndIdle(DateTime.UtcNow.AddMinutes(1));
            return MongoClusters.OpenCount;
        }
    }
}
