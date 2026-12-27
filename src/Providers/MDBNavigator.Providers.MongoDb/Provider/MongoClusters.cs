using MDBNavigator.Providers.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Events;
using MongoDB.Driver.Core.Servers;
using System.Net;

namespace MDBNavigator.Providers.MongoDb
{
    // Where the driver's clients come from. A MongoClient isn't a connection: it has a pool of them and two threads that watch the
    // server. One per request would sign in anew for every click in the tree, so requests with the same settings share one, as they
    // share a pool with the other providers' drivers. One that nobody has used for a while is ended, so that no thread goes on
    // asking a server that its user has left.
    internal static class MongoClusters
    {
        // Sent to the server with every connection, so a DBA can tell this app's sessions from others.
        private const string ApplicationName = "MDBNavigator";

        // Where MongoDB keeps users unless it is told otherwise.
        internal const string DefaultSignInDatabase = "admin";

        internal const string NeedsSignIn = "This server asks for a user name and a password.";
        internal const string PasswordNotAllowed = "This password can't be one of a MongoDB user: it has a character that isn't allowed there, such as a control character. "
            + "That can happen when it was copied from somewhere.";
        internal const string TlsRefused = "The server ended the encrypted connection. A server that asks for a client certificate isn't supported.";
        internal const string NotMongoDb = "The server doesn't answer as a MongoDB server does. It may be another one, or it may accept only encrypted connections: "
            + "SSL mode \"require\" says more.";

        internal static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan PingLimit = TimeSpan.FromSeconds(3);

        private static readonly Lock Gate = new();
        private static readonly Dictionary<Key, Cluster> Open = [];
        private static Timer? _sweep;

        // Everything that decides whom the connections reach and as whom. Never printed: it holds the password.
        private sealed record Key(string Addresses, int Port, string UserName, string Password, string SignInDatabase, EncryptionMode Mode, string CertificateName)
        {
            public override string ToString() => nameof(Key);
        }

        private sealed class Cluster(MongoClient client, MongoServerInfo server)
        {
            public MongoClient Client { get; } = client;
            public MongoServerInfo Server { get; } = server;
            public MongoSampling Sampling { get; } = new();
            public int Leases { get; set; }
            public DateTime LastUsedUtc { get; set; }
        }

        // One user's hold on a shared client. Disposing it gives it back.
        internal sealed class Lease : IDisposable
        {
            private readonly Key _key;
            private Cluster? _cluster;

            private Lease(Key key, Cluster cluster)
            {
                _key = key;
                _cluster = cluster;
                Client = cluster.Client;
                Server = cluster.Server;
                Sampling = cluster.Sampling;
            }

            public IMongoClient Client { get; }
            public MongoServerInfo Server { get; }
            // One for all who share the client.
            public MongoSampling Sampling { get; }

            internal static async Task<Lease> TakeAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, CancellationToken ct)
            {
                var key = KeyOf(settings, addresses);
                if (Take(key) is { } existing)
                {
                    var lease = new Lease(key, existing);
                    try
                    {
                        // One round trip, as a pooled connection of the other drivers makes: a server that has gone, or was started again
                        // with other settings, is noticed here and not in the middle of the user's work.
                        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        limit.CancelAfter(PingLimit);
                        await MongoCommands.RunAsync(existing.Client.GetDatabase(DefaultSignInDatabase), new BsonDocument("ping", 1), limit.Token);
                        return lease;
                    }
                    catch (Exception)
                    {
                        // Not when the caller has gone: that says nothing about the server, and the others would all have to connect anew.
                        if (!ct.IsCancellationRequested)
                        {
                            Forget(key, existing);
                        }
                        lease.Dispose();
                        ct.ThrowIfCancellationRequested();
                    }
                }
                return new Lease(key, Add(key, await OpenAsync(settings, addresses, ct)));
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _cluster, null) is { } cluster)
                {
                    GiveBack(_key, cluster);
                }
            }
        }

        internal static int OpenCount
        {
            get
            {
                lock (Gate)
                {
                    return Open.Count;
                }
            }
        }

        internal static string SignInDatabaseOf(ConnectionSettings settings)
            => string.IsNullOrWhiteSpace(settings.DatabaseName) ? DefaultSignInDatabase : settings.DatabaseName;

        private static Key KeyOf(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses)
            => new(string.Join(',', addresses), settings.Port, settings.UserName, settings.Password, settings.UserName.Length == 0 ? "" : SignInDatabaseOf(settings),
                settings.EffectiveEncryption.Mode,
                // A connection checked for one name must not be handed out for another name at the same address.
                settings.EffectiveEncryption.ChecksCertificate ? ConnectionEncryption.CertificateNameOf(settings.ServerName).ToLowerInvariant() : "");

        private static Cluster? Take(Key key)
        {
            lock (Gate)
            {
                if (!Open.TryGetValue(key, out var cluster))
                {
                    return null;
                }
                cluster.Leases++;
                return cluster;
            }
        }

        // Two requests may have opened one for the same key at the same time: the second one's is ended, and it gets the first one's.
        private static Cluster Add(Key key, Cluster opened)
        {
            lock (Gate)
            {
                if (Open.TryGetValue(key, out var first))
                {
                    End(opened);
                    opened = first;
                }
                else
                {
                    Open.Add(key, opened);
                    _sweep ??= new Timer(_ => EndIdle(DateTime.UtcNow - IdleLimit), null, SweepInterval, SweepInterval);
                }
                opened.Leases++;
                return opened;
            }
        }

        // Nobody gets it any more. Whoever still has it keeps it; the last one ends it (GiveBack).
        private static void Forget(Key key, Cluster cluster)
        {
            lock (Gate)
            {
                if (Open.TryGetValue(key, out var current) && ReferenceEquals(current, cluster))
                {
                    Open.Remove(key);
                }
            }
        }

        private static void GiveBack(Key key, Cluster cluster)
        {
            lock (Gate)
            {
                cluster.Leases--;
                cluster.LastUsedUtc = DateTime.UtcNow;
                if (cluster.Leases == 0 && !(Open.TryGetValue(key, out var current) && ReferenceEquals(current, cluster)))
                {
                    End(cluster);
                }
            }
        }

        // Internal for the tests, which can't wait for the timer.
        internal static void EndIdle(DateTime lastUsedBeforeUtc)
        {
            lock (Gate)
            {
                foreach (var (key, cluster) in Open.Where(pair => pair.Value.Leases == 0 && pair.Value.LastUsedUtc <= lastUsedBeforeUtc).ToList())
                {
                    Open.Remove(key);
                    End(cluster);
                }
                if (Open.Count == 0)
                {
                    _sweep?.Dispose();
                    _sweep = null;
                }
            }
        }

        // MongoClient.Dispose doesn't do this: its connections and threads would stay as long as the process. In the background, because it
        // closes connections, and callers hold the lock.
        private static void End(Cluster cluster) => End(cluster.Client);

        private static void End(MongoClient client)
            => _ = Task.Run(() => ClusterRegistry.Instance.UnregisterAndDisposeCluster(client.Cluster));

        private static async Task<Cluster> OpenAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, CancellationToken ct)
        {
            var found = await MongoServerProbe.FindAsync(settings, addresses, ct);
            try
            {
                return await OpenAsync(settings, found.Address, found.Tls, ct);
            }
            // The handshake worked and the server refused afterwards: it wants a client certificate, for example. With prefer it is asked
            // without TLS then, as a server is that has none.
            catch (MongoDatabaseException ex) when (found.Tls && ex.Message == TlsRefused && settings.EffectiveEncryption.Mode == EncryptionMode.Prefer)
            {
                return await OpenAsync(settings, found.Address, tls: false, ct);
            }
        }

        private static async Task<Cluster> OpenAsync(ConnectionSettings settings, IPAddress address, bool tls, CancellationToken ct)
        {
            // The driver's watcher fails at once when the server isn't one it understands, but a command goes on waiting for a better
            // answer until its time is up. So whichever comes first counts.
            var refused = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
            var client = new MongoClient(SettingsFor(settings, address, tls, refused));
            try
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var first = FirstCommandsAsync(settings, client, stop.Token);
                // Not MongoPatience.WithinAsync: the driver computes the sign-in's hash without looking at a token, as long as the server
                // wants it to. Nobody waits for that here.
                var limit = Task.Delay(MongoPatience.Connect, stop.Token);
                var ended = await Task.WhenAny(first, refused.Task, limit);
                await stop.CancelAsync();
                if (ended != first && !first.IsCompletedSuccessfully)
                {
                    // Its own end is of no interest any more.
                    _ = first.ContinueWith(task => task.Exception, TaskScheduler.Default);
                    ct.ThrowIfCancellationRequested();
                    if (ended == limit)
                    {
                        throw new MongoDatabaseException(MongoPatience.NoAnswer(MongoPatience.Connect));
                    }
                    throw MongoErrors.InnerOf<ServerCertificateException>(await refused.Task) as Exception ?? new MongoDatabaseException(tls ? TlsRefused : NotMongoDb);
                }
                return new Cluster(client, await first);
            }
            catch
            {
                End(client);
                throw;
            }
        }

        private static async Task<MongoServerInfo> FirstCommandsAsync(ConnectionSettings settings, MongoClient client, CancellationToken ct)
        {
            try
            {
                var admin = client.GetDatabase(DefaultSignInDatabase);
                // The first command also signs in.
                var server = MongoServerInfo.Parse(await MongoCommands.RunAsync(admin, new BsonDocument("buildInfo", 1), ct));
                if (settings.UserName.Length == 0)
                {
                    // A server that wants a sign-in answers buildInfo without one, and refuses everything else.
                    (await MongoCommands.RunRawAsync(admin, null, new BsonDocument { { "listDatabases", 1 }, { "nameOnly", true } }, ct)).Dispose();
                }
                return server;
            }
            // SCRAM-SHA-256 has a list of what can't be in a password, and the driver checks it before it sends anything.
            catch (MongoConnectionException ex) when (settings.UserName.Length > 0 && ex.InnerException?.GetType() == typeof(ArgumentException))
            {
                throw new MongoDatabaseException(PasswordNotAllowed);
            }
            catch (Exception ex) when (MongoErrors.InnerOf<ServerCertificateException>(ex) is null && MongoErrors.From(ex) is { } error)
            {
                throw error.Code == MongoErrors.AuthenticationFailed && ex is MongoAuthenticationException ? new MongoDatabaseException(SignInFailed(settings), error.Code, error.CodeName)
                    : error.Code == MongoErrors.Unauthorized && settings.UserName.Length == 0 ? new MongoDatabaseException(NeedsSignIn, error.Code, error.CodeName)
                    // The dialog shows the message alone, so the hint goes into it; and only there, for the describer would show it again.
                    : error.Hint is { } hint ? new MongoDatabaseException(error.With(hint).Message, error.Code, error.CodeName) { Detail = error.Detail } : error;
            }
        }

        // MongoDB keeps a user in one database, and the same name in another one is another user; it doesn't say which part was wrong.
        internal static string SignInFailed(ConnectionSettings settings)
            => string.IsNullOrWhiteSpace(settings.DatabaseName)
                ? $"Sign-in failed: wrong user name or password. The user was looked up in the database \"{DefaultSignInDatabase}\"; for a user of another database, "
                    + "put its name into the Database field."
                : $"Sign-in failed: wrong user name or password. The user was looked up in the database \"{settings.DatabaseName}\", from the Database field; for a user of "
                    + $"\"{DefaultSignInDatabase}\", leave the field empty.";

        // Internal for the tests.
        internal static MongoClientSettings SettingsFor(ConnectionSettings settings, IPAddress address, bool tls, TaskCompletionSource<Exception> refused)
        {
            var result = new MongoClientSettings
            {
                // The address the guard checked, never the name (IDatabaseProvider).
                Server = new MongoServerAddress(address.ToString(), settings.Port),
                // Otherwise the driver would go on to the members a replica set names, which the guard never saw.
                DirectConnection = true,
                ApplicationName = ApplicationName,
                UseTls = tls,
                ConnectTimeout = MongoServerProbe.ConnectLimit,
                ServerSelectionTimeout = TimeSpan.FromSeconds(10),
                WaitQueueTimeout = TimeSpan.FromSeconds(10),
                MaxConnectionIdleTime = IdleLimit,
                // One question every 30 seconds, instead of a third connection on which the server reports without a pause.
                ServerMonitoringMode = ServerMonitoringMode.Poll,
                HeartbeatInterval = TimeSpan.FromSeconds(30),
                // A command runs once: the user sees its error and decides.
                RetryReads = false,
                RetryWrites = false,
                // A delegate of its own for each client. The driver gives clients with equal settings one shared cluster, compares this one
                // by reference, and nothing else in the settings says which certificate name was checked.
                ClusterConfigurator = builder => builder.Subscribe<ServerHeartbeatFailedEvent>(failed => refused.TrySetResult(failed.Exception))
            };
            if (tls)
            {
                result.SslSettings = new SslSettings
                {
                    CheckCertificateRevocation = false,
                    EnabledSslProtocols = MongoServerProbe.Protocols,
                    ServerCertificateValidationCallback = MongoCertificateCheck.For(settings)
                };
            }
            if (settings.UserName.Length > 0)
            {
                // SCRAM, whichever of its two kinds the server has for the user. The password itself is never sent.
                result.Credential = MongoCredential.CreateCredential(SignInDatabaseOf(settings), settings.UserName, settings.Password);
            }
            return result;
        }
    }
}
