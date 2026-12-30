using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Workbench.Application.ObjectConversion;
using MDBNavigator.Workbench.Application.ObjectConversion.CreateObject;
using Microsoft.Extensions.Logging.Abstractions;
using System.Data.Common;
using System.Net.Sockets;
using System.Runtime.CompilerServices;

namespace MDBNavigator.API.Tests
{
    // What Create does when a script fails in the middle, with a server that only plays a part: a real one can't be made to fail between
    // DROP and CREATE. No container.
    public class CreateObjectHandlerTests
    {
        private static readonly CreateSteps Replacing = new(["check", "drop check", "drop old", "create"], OldGoneAfter: 2, OldDefinition: "old", Note: "Lost.");

        private sealed class ServerError(string message) : DbException(message);

        private static Task<ObjectCreatedDto> CreateAsync(Server server)
            => new CreateObjectCommandHandler(server, new Describer(), NullLogger<CreateObjectCommandHandler>.Instance)
                .Handle(new CreateObjectCommand("user:tab", ObjectKind.Procedure, "1", "db", "s", "p", Replace: true, "text"), CancellationToken.None);

        [Fact]
        public async Task Every_script_runs_in_order()
        {
            var server = new Server(Replacing);

            var dto = await CreateAsync(server);

            Assert.Equal("Created", dto.Status);
            Assert.Equal("Lost.", dto.Note);
            Assert.Null(dto.Error);
            Assert.Equal(["check", "drop check", "drop old", "create"], server.Ran);
        }

        [Fact]
        public async Task A_failure_before_the_drop_restores_nothing()
        {
            var server = new Server(Replacing) { Fails = { ["check"] = new ServerError("no") } };

            var dto = await CreateAsync(server);

            Assert.Equal(("Failed", "no", null, null), (dto.Status, dto.Error, dto.Note, dto.OldDefinition));
            Assert.Equal(["check"], server.Ran);
        }

        // The note says what the DROP lost, if anything (MariaDB keeps the permissions).
        [Theory]
        [InlineData("Lost.", "The old procedure was made again. Lost.")]
        [InlineData(null, "The old procedure was made again.")]
        public async Task When_the_create_fails_the_old_object_is_made_again(string? lost, string note)
        {
            var server = new Server(Replacing with { Note = lost }) { Fails = { ["create"] = new ServerError("no") } };

            var dto = await CreateAsync(server);

            Assert.Equal(("Failed", "no", null), (dto.Status, dto.Error, dto.OldDefinition));
            Assert.Equal(note, dto.Note);
            Assert.Equal("old", server.Ran[^1]);
            // On a connection of its own.
            Assert.Equal(2, server.Opened);
        }

        [Fact]
        public async Task An_old_object_that_cannot_be_made_again_is_handed_to_the_user()
        {
            var server = new Server(Replacing) { Fails = { ["create"] = new ServerError("no"), ["old"] = new ServerError("neither") } };

            var dto = await CreateAsync(server);

            Assert.Equal(("Failed", "no", null, "old"), (dto.Status, dto.Error, dto.Note, dto.OldDefinition));
        }

        // The user may not drop it: it is still there, and the report must not say that it is gone.
        [Fact]
        public async Task When_the_drop_fails_the_old_object_is_still_there()
        {
            var server = new Server(Replacing) { Fails = { ["drop old"] = new ServerError("not allowed") } };

            var dto = await CreateAsync(server);

            Assert.Equal(("Failed", "not allowed", null, null), (dto.Status, dto.Error, dto.Note, dto.OldDefinition));
            Assert.DoesNotContain("old", server.Ran);
        }

        // The new object is there, so it isn't "Failed".
        [Theory]
        [InlineData(false, "The old procedure wasn't dropped: not allowed")]
        [InlineData(true, "It isn't known whether the old procedure was dropped: not allowed")]
        public async Task A_drop_that_fails_behind_the_create_is_said(bool unanswered, string note)
        {
            Exception failure = unanswered ? new TimeoutException("not allowed") : new ServerError("not allowed");
            var server = new Server(new CreateSteps(["create", "drop old"], Note: "Lost.")) { Fails = { ["drop old"] = failure } };

            var dto = await CreateAsync(server);

            Assert.Equal(("Created", null, note, null), (dto.Status, dto.Error, dto.Note, dto.OldDefinition));
        }

        public static TheoryData<Exception> Unanswered => new()
        {
            new TimeoutException("late"),
            new IOException("late", new SocketException(10054)),
            new InvalidOperationException("late", new TimeoutException()),
            new ChangesKeptException("late", null)
        };

        [Theory]
        [MemberData(nameof(Unanswered))]
        public async Task Without_an_answer_the_outcome_is_unknown(Exception exception)
        {
            var dto = await CreateAsync(new Server(new CreateSteps(["create"])) { Fails = { ["create"] = exception } });

            Assert.Equal(("Unknown", "late"), (dto.Status, dto.Error));
        }

        // The browser's request ends while the old object is gone.
        [Fact]
        public async Task A_request_that_is_given_up_stops_nothing()
        {
            using var request = new CancellationTokenSource();
            var server = new Server(Replacing) { OnRun = script => { if (script == "drop old") request.Cancel(); } };

            var dto = await new CreateObjectCommandHandler(server, new Describer(), NullLogger<CreateObjectCommandHandler>.Instance)
                .Handle(new CreateObjectCommand("user:tab", ObjectKind.Procedure, "1", "db", "s", "p", Replace: true, "text"), request.Token);

            Assert.Equal("Created", dto.Status);
            Assert.Equal("create", server.Ran[^1]);
        }

        private sealed class Describer : IDatabaseErrorDescriber
        {
            public string Describe(Exception exception) => exception.Message;
            public DatabaseErrorKind Classify(Exception exception) => DatabaseErrorKind.Other;
            public int? OffsetInScript(Exception exception, string script, StatementStarted statement) => null;
            public bool IsCancellation(Exception exception) => false;
        }

        // A server with an old procedure "p", which "drop old" takes away and "create" and "old" make.
        private sealed class Server(CreateSteps steps) : IDatabaseConnector, IDatabaseClient, IQueryRunner, IObjectConverter, INewObjectScripts
        {
            private bool _hasObject = true;

            public Dictionary<string, Exception> Fails { get; } = [];
            public Action<string>? OnRun { get; init; }
            public List<string> Ran { get; } = [];
            public int Opened { get; private set; }

            public Task<IDatabaseClient> OpenAsync(string sessionId, string connectionId, string? databaseName = null, CancellationToken ct = default)
            {
                Opened++;
                return Task.FromResult<IDatabaseClient>(this);
            }

            public async IAsyncEnumerable<QueryStreamItem> StreamQuery(string script, int batchSize, int? commandTimeoutSeconds = null, int? maxRowsPerResultSet = null,
                int? maxRowBytes = null, QueryStreamStats? stats = null, Action<QueryNotice>? onNotice = null, [EnumeratorCancellation] CancellationToken ct = default)
            {
                await Task.Yield();
                ct.ThrowIfCancellationRequested();
                Ran.Add(script);
                OnRun?.Invoke(script);
                if (Fails.TryGetValue(script, out var exception))
                {
                    throw exception;
                }
                _hasObject = script switch { "drop old" => false, "create" or "old" => true, _ => _hasObject };
                yield break;
            }

            public Task<ObjectTarget> ReadTarget(ObjectKind kind, string schema, string name, CancellationToken ct = default)
                => Task.FromResult(new ObjectTarget(null, null, _hasObject ? new ExistingObject("procedure", null) : null, this));

            public NewObject Read(string text) => new(ObjectKind.Procedure, text);
            public CreateSteps ForCreate(NewObject created, bool replace) => steps;

            public ServerType? ServerTypeOf(string sessionId, string connectionId) => ServerType.MySQL;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            public string DataSource => "";
            public ServerType ServerType => ServerType.MySQL;
            public string ProductName => "";
            public IQueryRunner Queries => this;
            public IObjectConverter Conversion => this;
            public string QualifiedName => "p";
            public ISchemaReader Schema => throw new NotSupportedException();
            public IScriptGenerator Scripts => throw new NotSupportedException();
            public IActivityReader Activity => throw new NotSupportedException();
            public ITableEditor TableData => throw new NotSupportedException();
            public ITableCopier TableCopy => throw new NotSupportedException();
            public ITableImporter TableImport => throw new NotSupportedException();
            public ITableTransferReader TransferReader => throw new NotSupportedException();
            public ITableTransferWriter TransferWriter => throw new NotSupportedException();
            public ITableSetWriter TableSets => throw new NotSupportedException();
            public Task<ObjectSource> ReadSource(ObjectKind kind, string schema, string name, CancellationToken ct = default) => throw new NotSupportedException();
            public string ForEditor(NewObject created, bool replace, IReadOnlyList<string> comments) => throw new NotSupportedException();
            public IAsyncEnumerable<QueryStreamItem> StreamPlan(string script, bool analyze, int? commandTimeoutSeconds = null, int? maxRowBytes = null, CancellationToken ct = default)
                => throw new NotSupportedException();
        }
    }
}
