using MDBNavigator.API.Middleware;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.PostgreSQL;
using MDBNavigator.Workbench.Application.CsvImport;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using System.Data.Common;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // How the error middleware answers what the providers and the app throw: pure, no server.
    public class ExceptionMiddlewareTests
    {
        private sealed class ProductionEnvironment : IHostEnvironment
        {
            public string EnvironmentName { get; set; } = "Production";
            public string ApplicationName { get; set; } = "MDBNavigator.API";
            public string ContentRootPath { get; set; } = "";
            public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        }

        // Runs the middleware around an action that throws; returns what it wrote.
        private static async Task<(int Status, string Body)> RunAsync(Exception thrown, bool aborted = false, ILogger<ExceptionMiddleware>? log = null)
        {
            var services = new ServiceCollection();
            services.AddSingleton<IProviderErrorDescriber, PostgresErrorDescriber>();
            services.AddSingleton<IDatabaseErrorDescriber, DatabaseErrorDescribers>();
            using var provider = services.BuildServiceProvider();

            var context = new DefaultHttpContext { RequestServices = provider };
            context.Response.Body = new MemoryStream();
            if (aborted)
            {
                context.RequestAborted = new CancellationToken(canceled: true);
            }

            await new ExceptionMiddleware(_ => throw thrown, log ?? NullLogger<ExceptionMiddleware>.Instance, new ProductionEnvironment())
                .InvokeAsync(context);

            context.Response.Body.Position = 0;
            return (context.Response.StatusCode, await new StreamReader(context.Response.Body).ReadToEndAsync());
        }

        private static string MessageOf(string body) => JsonDocument.Parse(body).RootElement.GetProperty("message").GetString()!;

        [Fact]
        public async Task A_feature_the_server_type_lacks_is_a_400_that_names_it()
        {
            var (status, body) = await RunAsync(new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.CancelQuery));

            Assert.Equal(400, status);
            Assert.Equal("Not available for MS SQL Server.", MessageOf(body));
        }

        [Fact]
        public async Task A_server_type_without_a_provider_is_still_a_400()
        {
            var (status, body) = await RunAsync(new NotSupportedException("No provider registered for server type 'MSSQLServer'."));

            Assert.Equal(400, status);
            Assert.Equal("No provider registered for server type 'MSSQLServer'.", MessageOf(body));
        }

        private sealed class Recorder : ILogger<ExceptionMiddleware>
        {
            public List<string> Lines { get; } = [];
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => Lines.Add($"{formatter(state, exception)} {exception}");
        }

        [Fact]
        public async Task A_value_from_a_file_is_in_the_answer_and_not_in_the_log()
        {
            var log = new Recorder();
            var (status, body) = await RunAsync(new CsvFormatException("Line 2, column id: not a number.", 2, "secret"), log: log);

            Assert.Equal(400, status);
            Assert.Equal("Line 2, column id: not a number. The value is \"secret\".", MessageOf(body));
            Assert.Contains("Line 2, column id", Assert.Single(log.Lines));
            Assert.DoesNotContain("secret", log.Lines[0]);
        }

        [Fact]
        public async Task A_database_error_is_described_by_its_provider()
        {
            var (status, body) = await RunAsync(new PostgresException("relation \"x\" does not exist", "ERROR", "ERROR", "42P01", hint: "h"));

            Assert.Equal(400, status);
            Assert.Equal("42P01: relation \"x\" does not exist\nHINT: h", MessageOf(body));
        }

        [Fact]
        public async Task An_error_of_the_apps_own_database_is_a_500_in_plain_words()
        {
            var log = new Recorder();
            var (status, body) = await RunAsync(new SqliteException("SQLite Error 19: 'UNIQUE constraint failed: saved_queries.name'.", 19, 2067), log: log);

            Assert.Equal(500, status);
            Assert.Equal("The app could not use its own database. Please try again later.", MessageOf(body));
            Assert.DoesNotContain("saved_queries", body);
            // SQLite's number says what went wrong; its words stay out of the log too.
            Assert.Contains("with SQLite error 2067: SqliteException", Assert.Single(log.Lines));
            Assert.DoesNotContain("saved_queries", log.Lines[0]);
        }

        // As the SQLite provider's SqliteFileException, which only that provider can name.
        private sealed class FileError(string message) : SqliteException(message, 1);

        // As the SQLite provider's errors that its describer leaves alone (a file that changed, a folder that can't be read).
        private sealed class FolderError(string message) : DbException(message);

        [Fact]
        public async Task An_error_with_a_users_SQLite_file_is_still_a_400_with_its_message()
        {
            var (status, body) = await RunAsync(new FileError("no such table: customer"));

            Assert.Equal(400, status);
            Assert.Equal("no such table: customer", MessageOf(body));

            (status, body) = await RunAsync(new FolderError("The file was changed by another program."));

            Assert.Equal(400, status);
            Assert.Equal("The file was changed by another program.", MessageOf(body));
        }

        [Fact]
        public async Task A_cancelled_command_of_an_aborted_request_gets_no_answer()
        {
            var (status, body) = await RunAsync(new PostgresException("canceling statement due to user request", "ERROR", "ERROR", "57014"), aborted: true);

            Assert.Equal(200, status);
            Assert.Equal("", body);
        }

        [Fact]
        public async Task A_database_error_that_is_not_a_cancel_is_still_answered_when_the_request_was_aborted()
        {
            var (status, body) = await RunAsync(new PostgresException("relation \"x\" does not exist", "ERROR", "ERROR", "42P01"), aborted: true);

            Assert.Equal(400, status);
            Assert.Equal("42P01: relation \"x\" does not exist", MessageOf(body));
        }

        [Fact]
        public async Task An_operation_cancelled_of_an_aborted_request_gets_no_answer()
        {
            var (status, body) = await RunAsync(new OperationCanceledException(), aborted: true);

            Assert.Equal(200, status);
            Assert.Equal("", body);
        }

        [Fact]
        public async Task A_cancelled_command_of_an_open_request_is_an_error()
        {
            var (status, body) = await RunAsync(new PostgresException("canceling statement due to statement timeout", "ERROR", "ERROR", "57014"));

            Assert.Equal(400, status);
            Assert.Equal("57014: canceling statement due to statement timeout", MessageOf(body));
        }
    }
}
