using MDBNavigator.Providers.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using MongoDB.Bson;
using MongoDB.Driver;
using MySqlConnector;
using Npgsql;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // One server of a conversion: a database of the conversion's own with two tables, item and sale, and the same rows on every server.
    // The database's name is fixed on purpose: it goes into the AI prompt, so a random one would make every recording old. Each conversion has a name of
    // its own, so no database is made twice in one server, and no connection in a driver's pool is left to one that was dropped.
    // Every statement goes with "\n" line ends: a raw string has "\r\n" in a Windows checkout, the servers keep it in the definition, and the prompt would
    // differ between a PC and CI.
    internal abstract class ConversionSide : IAsyncDisposable
    {
        public abstract object ConnectBody { get; }
        public abstract ConversionCalls.Place PlaceOf(string connectionId, string name);
        // The database with the two tables and their rows, and the object to convert.
        public abstract Task MakeAsync(string? definition);
        // Its rows, a line each; a statement without rows gives none.
        public abstract Task<List<string>> RunAsync(string sql);
        // Drops the database.
        public abstract ValueTask DisposeAsync();

        // The same rows for every server that takes several in one INSERT.
        protected static readonly string[] Rows =
        [
            "INSERT INTO item (id, name, price, stock, added) VALUES (1, 'Lamp', 19.90, 5, '2026-01-10'), (2, 'Desk', 120.00, 0, '2026-02-01'), (3, 'chair', 45.50, 12, '2025-12-31')",
            "INSERT INTO sale (id, item_id, quantity, sold_at, buyer) VALUES (1, 1, 2, '2026-03-01 09:30:00', 'Ann'), (2, 1, 1, '2026-03-01 18:45:00', 'Bob'), "
                + "(3, 3, 4, '2026-03-02 08:00:00', 'Ann'), (4, 3, 1, '2026-03-05 12:00:00', NULL)"
        ];

        // The tables, their rows and the object, if there is one.
        protected static string[] Script(string[] tables, string[] rows, string? definition)
            => definition is null ? [.. tables, .. rows] : [.. tables, .. rows, definition];

        protected static async Task ExecuteAsync(DbConnection connection, params string[] statements)
        {
            await using (connection)
            {
                await connection.OpenAsync();
                foreach (var statement in statements)
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = statement.ReplaceLineEndings("\n");
                    await command.ExecuteNonQueryAsync();
                }
            }
        }

        // Every result of the statement: an error behind the first one would go unseen otherwise (SQL Server's).
        protected static async Task<List<string>> LinesAsync(DbConnection connection, string sql)
        {
            await using (connection)
            {
                if (connection.State != ConnectionState.Open)
                {
                    await connection.OpenAsync();
                }
                await using var command = connection.CreateCommand();
                command.CommandText = sql.ReplaceLineEndings("\n");
                await using var reader = await command.ExecuteReaderAsync();
                var lines = new List<string>();
                do
                {
                    while (await reader.ReadAsync())
                    {
                        lines.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(i => Text(reader.IsDBNull(i) ? null : reader.GetValue(i)))));
                    }
                }
                while (await reader.NextResultAsync());
                return lines;
            }
        }

        // One form for the values of every server: 59.70 and 59.7 are the same, and so is a date with and without midnight.
        protected static string Text(object? value) => value switch
        {
            null or DBNull => "<null>",
            bool flag => flag ? "1" : "0",
            byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal
                => Convert.ToDecimal(value, CultureInfo.InvariantCulture).ToString("0.############", CultureInfo.InvariantCulture),
            DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTime time => time.ToString(time.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
        };
    }

    // In the PostgreSQL of a fixture's app.
    internal sealed class PostgresSide : ConversionSide
    {
        private static readonly string[] Tables =
        [
            "create table item (id int primary key, name varchar(50) not null, price numeric(10,2) not null, stock int not null, added date not null);",
            "create table sale (id int primary key, item_id int not null references item (id), quantity int not null, sold_at timestamp not null, buyer varchar(30));"
        ];

        private readonly AppFixture _app;
        private readonly string _database;

        public PostgresSide(AppFixture app, string name)
        {
            _app = app;
            _database = $"conv_{name}";
        }

        public override object ConnectBody => _app.ConnectBody();

        public override ConversionCalls.Place PlaceOf(string connectionId, string name) => new(connectionId, _database, "public", name);

        public override async Task MakeAsync(string? definition)
        {
            await ExecuteAsync(Connection(AppFixture.Database), $"create database {_database}");
            await ExecuteAsync(Connection(_database), Script(Tables, Rows, definition));
        }

        public override Task<List<string>> RunAsync(string sql) => LinesAsync(Connection(_database), sql);

        public override async ValueTask DisposeAsync() => await ExecuteAsync(Connection(AppFixture.Database), $"drop database if exists {_database} with (force)");

        private NpgsqlConnection Connection(string database) => new(new NpgsqlConnectionStringBuilder
        {
            Host = _app.PgHost, Port = _app.PgPort, Username = AppFixture.PgUser, Password = AppFixture.PgPassword, Database = database, Pooling = false
        }.ConnectionString);
    }

    // On a fixture's SQL Server or a neighbour's.
    internal sealed class SqlServerSide : ConversionSide
    {
        private static readonly string[] Tables =
        [
            "CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, name nvarchar(50) NOT NULL, price decimal(10,2) NOT NULL, stock int NOT NULL, added date NOT NULL);",
            "CREATE TABLE dbo.sale (id int NOT NULL PRIMARY KEY, item_id int NOT NULL REFERENCES dbo.item (id), quantity int NOT NULL, sold_at datetime2(0) NOT NULL, buyer nvarchar(30) NULL);"
        ];

        private readonly string _host;
        private readonly int _port;
        private readonly string _database;

        public SqlServerSide(string host, int port, string name)
        {
            _host = host;
            _port = port;
            _database = $"conv_{name}";
        }

        public override object ConnectBody => new
        {
            serverType = "MS SQL Server", serverName = _host, port = _port, userName = SqlServerAppFixture.SaUser, password = SqlServerAppFixture.SaPassword, databaseName = _database
        };

        public override ConversionCalls.Place PlaceOf(string connectionId, string name) => new(connectionId, _database, "dbo", name);

        public override async Task MakeAsync(string? definition)
        {
            // SqlServerClient sets SqlClient up for this process, which has to happen before its first SqlConnection.
            RuntimeHelpers.RunClassConstructor(typeof(SqlServerClient).TypeHandle);
            await ExecuteAsync(Connection("master"), $"CREATE DATABASE {_database}");
            // A statement each: CREATE PROCEDURE, FUNCTION and VIEW have to be first in their batch.
            await ExecuteAsync(Connection(_database), Script(Tables, Rows, definition));
        }

        public override Task<List<string>> RunAsync(string sql) => LinesAsync(Connection(_database), sql);

        public override async ValueTask DisposeAsync() => await ExecuteAsync(Connection("master"),
            $"IF DB_ID('{_database}') IS NOT NULL BEGIN ALTER DATABASE {_database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {_database}; END");

        private SqlConnection Connection(string database) => new(new SqlConnectionStringBuilder
        {
            DataSource = $"tcp:{_host},{_port}", UserID = SqlServerAppFixture.SaUser, Password = SqlServerAppFixture.SaPassword, InitialCatalog = database,
            TrustServerCertificate = true, Pooling = false
        }.ConnectionString);
    }

    // MySQL or MariaDB.
    internal sealed class MySqlSide : ConversionSide
    {
        // stock is UNSIGNED, which a subtraction has to mind.
        private static readonly string[] Tables =
        [
            "CREATE TABLE item (id int NOT NULL PRIMARY KEY, name varchar(50) NOT NULL, price decimal(10,2) NOT NULL, stock int unsigned NOT NULL, added date NOT NULL);",
            "CREATE TABLE sale (id int NOT NULL PRIMARY KEY, item_id int NOT NULL, quantity int NOT NULL, sold_at datetime NOT NULL, buyer varchar(30) NULL, FOREIGN KEY (item_id) REFERENCES item (id));"
        ];

        private readonly string _host;
        private readonly int _port;
        private readonly string _database;

        public MySqlSide(string host, int port, string name)
        {
            _host = host;
            _port = port;
            _database = $"conv_{name}";
        }

        public override object ConnectBody => new
        {
            serverType = "MySQL", serverName = _host, port = _port, userName = MySqlServerFixture.RootUser, password = MySqlServerFixture.RootPassword, databaseName = _database
        };

        // The schema is the database.
        public override ConversionCalls.Place PlaceOf(string connectionId, string name) => new(connectionId, _database, _database, name);

        public override async Task MakeAsync(string? definition)
        {
            await ExecuteAsync(Connection(""), $"CREATE DATABASE {_database}");
            await ExecuteAsync(Connection(_database), Script(Tables, Rows, definition));
        }

        public override Task<List<string>> RunAsync(string sql) => LinesAsync(Connection(_database), sql);

        public override async ValueTask DisposeAsync() => await ExecuteAsync(Connection(""), $"DROP DATABASE IF EXISTS {_database}");

        private MySqlConnection Connection(string database) => new(new MySqlConnectionStringBuilder
        {
            Server = _host, Port = (uint)_port, UserID = MySqlServerFixture.RootUser, Password = MySqlServerFixture.RootPassword, Database = database, Pooling = false
        }.ConnectionString);
    }

    // A user of the conversion's own, whose schema is the database.
    internal sealed class OracleSide : ConversionSide
    {
        private static readonly string[] Tables =
        [
            "CREATE TABLE item (id NUMBER(10) PRIMARY KEY, name VARCHAR2(50 CHAR) NOT NULL, price NUMBER(10,2) NOT NULL, stock NUMBER(10) NOT NULL, added DATE NOT NULL)",
            "CREATE TABLE sale (id NUMBER(10) PRIMARY KEY, item_id NUMBER(10) NOT NULL REFERENCES item (id), quantity NUMBER(10) NOT NULL, sold_at DATE NOT NULL, buyer VARCHAR2(30 CHAR))"
        ];

        // A row each, and dates that don't depend on the session's format.
        private static readonly string[] OracleRows =
        [
            "INSERT INTO item VALUES (1, 'Lamp', 19.90, 5, DATE '2026-01-10')",
            "INSERT INTO item VALUES (2, 'Desk', 120.00, 0, DATE '2026-02-01')",
            "INSERT INTO item VALUES (3, 'chair', 45.50, 12, DATE '2025-12-31')",
            "INSERT INTO sale VALUES (1, 1, 2, TO_DATE('2026-03-01 09:30:00', 'YYYY-MM-DD HH24:MI:SS'), 'Ann')",
            "INSERT INTO sale VALUES (2, 1, 1, TO_DATE('2026-03-01 18:45:00', 'YYYY-MM-DD HH24:MI:SS'), 'Bob')",
            "INSERT INTO sale VALUES (3, 3, 4, TO_DATE('2026-03-02 08:00:00', 'YYYY-MM-DD HH24:MI:SS'), 'Ann')",
            "INSERT INTO sale VALUES (4, 3, 1, TO_DATE('2026-03-05 12:00:00', 'YYYY-MM-DD HH24:MI:SS'), NULL)"
        ];

        private readonly OracleServerFixture _fixture;
        private readonly string _user;
        private OracleTestSchema? _schema;

        public OracleSide(OracleServerFixture fixture, string name)
        {
            _fixture = fixture;
            _user = $"CONV_{name.ToUpperInvariant()}";
        }

        public override object ConnectBody => _fixture.ConnectBody(_user, OracleTestSchema.Password);

        // The user twice, and the object's name in capitals, as Oracle stores it.
        public override ConversionCalls.Place PlaceOf(string connectionId, string name) => new(connectionId, _user, _user, name.ToUpperInvariant());

        public override async Task MakeAsync(string? definition)
        {
            _schema = await OracleTestSchema.CreateAsync(_fixture, user: _user);
            await _schema.ExecAsync(Script(Tables, OracleRows, definition));
        }

        public override async Task<List<string>> RunAsync(string sql) => await LinesAsync(await _schema!.OpenAsync(), sql);

        public override async ValueTask DisposeAsync()
        {
            if (_schema is not null)
            {
                await _schema.DisposeAsync();
            }
        }
    }

    // The app's own file shop.db, which goes with the app.
    internal sealed class SqliteSide : ConversionSide
    {
        // Dates are text.
        private static readonly string[] Tables =
        [
            "create table item (id integer primary key, name varchar(50) not null, price numeric(10,2) not null, stock int not null, added text not null);",
            "create table sale (id integer primary key, item_id int not null references item (id), quantity int not null, sold_at text not null, buyer varchar(30));"
        ];

        private readonly SqliteCopyApp _app;

        public SqliteSide(SqliteCopyApp app) => _app = app;

        public override object ConnectBody => SqliteAppFixture.ConnectBody();

        public override ConversionCalls.Place PlaceOf(string connectionId, string name) => new(connectionId, SqliteCopyApp.Database, "main", name);

        public override Task MakeAsync(string? definition)
        {
            foreach (var statement in Script(Tables, Rows, definition))
            {
                _app.Exec(statement.ReplaceLineEndings("\n"));
            }
            return Task.CompletedTask;
        }

        public override Task<List<string>> RunAsync(string sql)
            => LinesAsync(new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _app.PathOf(), Pooling = false }.ConnectionString), sql);

        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // Only a target: the collection item, and no object.
    internal sealed class MongoSide : ConversionSide
    {
        private readonly MongoServerFixture _fixture;
        private readonly string _database;
        private readonly MongoClient _client;

        public MongoSide(MongoServerFixture fixture, string name)
        {
            _fixture = fixture;
            _database = $"conv_{name}";
            _client = fixture.Client();
        }

        public override object ConnectBody => _fixture.ConnectBody();

        // The schema is the database.
        public override ConversionCalls.Place PlaceOf(string connectionId, string name) => new(connectionId, _database, _database, name);

        public override async Task MakeAsync(string? definition)
        {
            if (definition is not null)
            {
                throw new NotSupportedException("No conversion from MongoDB is tested here.");
            }
            await _client.GetDatabase(_database).GetCollection<BsonDocument>("item").InsertManyAsync(
            [
                Item(1, "Lamp", 19.90m, 5, new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc)),
                Item(2, "Desk", 120.00m, 0, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc)),
                Item(3, "chair", 45.50m, 12, new DateTime(2025, 12, 31, 0, 0, 0, DateTimeKind.Utc))
            ]);
        }

        private static BsonDocument Item(int id, string name, decimal price, int stock, DateTime added) => new()
        {
            { "_id", id }, { "name", name }, { "price", new BsonDecimal128(new Decimal128(price)) }, { "stock", stock }, { "added", new BsonDateTime(added) }
        };

        // Not SQL: "collection: field, field" reads that collection or view, sorted by the first field.
        public override async Task<List<string>> RunAsync(string sql)
        {
            var parts = sql.Split(':', 2);
            var fields = parts[1].Split(',', StringSplitOptions.TrimEntries);
            var documents = await _client.GetDatabase(_database).GetCollection<BsonDocument>(parts[0])
                .Find(FilterDefinition<BsonDocument>.Empty).Sort(Builders<BsonDocument>.Sort.Ascending(fields[0])).ToListAsync();
            return [.. documents.Select(document => string.Join('|', fields.Select(field => Text(Value(document.GetValue(field, BsonNull.Value))))))];
        }

        private static object? Value(BsonValue value) => value switch
        {
            { IsBsonNull: true } => null,
            BsonDecimal128 number => Decimal128.ToDecimal(number.Value),
            _ => BsonTypeMapper.MapToDotNetValue(value)
        };

        public override async ValueTask DisposeAsync()
        {
            await _client.DropDatabaseAsync(_database);
            _client.Dispose();
        }
    }
}
