using MongoDB.Bson;
using MongoDB.Driver;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Testcontainers.MongoDb;

namespace MDBNavigator.API.Tests.Infrastructure
{
    [CollectionDefinition(Name)]
    public sealed class MongoCollection : ICollectionFixture<MongoAppFixture>
    {
        public const string Name = "API with MongoDB";
    }

    // One MongoDB 8.0 container for every MongoDB test. It takes connections with and without TLS (preferTLS); its certificate is for
    // CertificateHost, from no authority this PC trusts.
    public sealed class MongoAppFixture : MongoServerFixture
    {
        public const string CertificateHost = "db.example.test";
        // May read the database smoke; a user of the database admin.
        public const string ReaderUser = "smoke_reader";
        // May read and write smoke; a user of the database smoke itself.
        public const string OwnUser = "smoke_own";
        // May read one collection, and nothing else about the database.
        public const string OneUser = "smoke_one";
        public const string NothingUser = "smoke_nothing";
        public const string UserPassword = "Smoke-user-1";

        public const string View = "film_names";

        private readonly MongoDbContainer _container = new MongoDbBuilder("mongo:8.0")
            .WithUsername(RootUser)
            .WithPassword(RootPassword)
            .WithResourceMapping(Encoding.ASCII.GetBytes(CertificatePem()), "/tls/server.pem")
            // A quarter of a gigabyte is the least cache it takes.
            .WithCommand("--wiredTigerCacheSizeGB", "0.25", "--tlsMode", "preferTLS", "--tlsCertificateKeyFile", "/tls/server.pem",
                "--tlsCAFile", "/tls/server.pem", "--tlsAllowConnectionsWithoutCertificates")
            .Build();

        public override string ProductName => "MongoDB 8.0";

        protected override async Task<(string Host, int Port)> StartServerAsync()
        {
            await _container.StartAsync();
            return (_container.Hostname, _container.GetMappedPublicPort(MongoDbBuilder.MongoDbPort));
        }

        protected override Task StopServerAsync() => _container.DisposeAsync().AsTask();

        // FerretDB has no views and no roles.
        protected override async Task SeedOwnAsync(IMongoClient client)
        {
            var smoke = client.GetDatabase(Database);
            var admin = client.GetDatabase("admin");
            foreach (var (database, command) in new[]
            {
                (smoke, $"{{ create: '{View}', viewOn: 'films', pipeline: [{{ $match: {{ year: {{ $gt: 1980 }} }} }}, {{ $project: {{ title: 1 }} }}] }}"),
                (admin, "{ createRole: 'one_collection', privileges: [{ resource: { db: 'smoke', collection: 'films' }, actions: ['find'] }], roles: [] }"),
                (admin, $"{{ createUser: '{ReaderUser}', pwd: '{UserPassword}', roles: [{{ role: 'read', db: 'smoke' }}] }}"),
                (admin, $"{{ createUser: '{OneUser}', pwd: '{UserPassword}', roles: ['one_collection'] }}"),
                (admin, $"{{ createUser: '{NothingUser}', pwd: '{UserPassword}', roles: [] }}"),
                (smoke, $"{{ createUser: '{OwnUser}', pwd: '{UserPassword}', roles: ['readWrite'] }}")
            })
            {
                await database.RunCommandAsync<BsonDocument>(BsonDocument.Parse(command));
            }
            // A text whose bytes aren't UTF-8, which a client can store and the driver itself won't write.
            var bytes = new BsonDocument { { "_id", 1 }, { "v", "a?b" } }.ToBson();
            bytes[Array.IndexOf(bytes, (byte)'?')] = 0xFF;
            await client.GetDatabase(RunDatabase).GetCollection<RawBsonDocument>("odd_text").InsertOneAsync(new RawBsonDocument(bytes));
        }

        // The key and the certificate in one file, as mongod reads them.
        private static string CertificatePem()
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest($"CN={CertificateHost}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(CertificateHost);
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
            return certificate.ExportCertificatePem() + "\n" + key.ExportPkcs8PrivateKeyPem() + "\n";
        }
    }
}
