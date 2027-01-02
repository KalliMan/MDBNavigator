using MDBNavigator.Workbench.Infrastructure.Assistant;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // The same call on each side, and what both have to give. One expected line "error: …" means that it fails with a message that has this text.
    internal sealed record ConversionStep(string OnSource, string OnTarget, params string[] Expected)
    {
        // A call that is written the same for both.
        public static ConversionStep Same(string sql, params string[] expected) => new(sql, sql, expected);
    }

    // One conversion from start to end: the original gives what the test expects, the recorded answer of the AI service is converted and created, and
    // what was created gives the same.
    internal static class RecordedConversion
    {
        private const string Error = "error: ";

        public static async Task RunAsync(string name, string kind, string definition, Func<SqliteCopyApp, ConversionSide> source,
            Func<SqliteCopyApp, ConversionSide> target, params ConversionStep[] steps)
        {
            var answers = new RecordedAnswers();
            // An app of the test's own, whose AI service is the recordings.
            await using var app = await SqliteCopyApp.StartAsync(settings: RecordedAnswers.AppSettings(), configureServices: services => services
                .AddHttpClient(OpenAiCompatibleAssistantClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => answers));
            // Both are dropped before the app ends, also when the test fails.
            await using var from = source(app);
            await using var to = target(app);

            await from.MakeAsync(definition);
            await to.MakeAsync(null);
            // Before anything is asked: a mistake in a test's own SQL costs no call.
            foreach (var step in steps)
            {
                await CheckAsync(from, "On the source", step.OnSource, step.Expected);
            }

            var sourcePlace = from.PlaceOf(await app.ConnectAsync(from.ConnectBody), name);
            var targetPlace = to.PlaceOf(await app.ConnectAsync(to.ConnectBody), name);
            answers.Use(name);
            var request = app.Client.PostAsJsonAsync("/api/objectConversion/convert", ConversionCalls.Body(sourcePlace, targetPlace, kind));
            await request;
            // Before the status, which says less.
            if (answers.Problem is { } problem)
            {
                Assert.Fail(problem);
            }
            var converted = await (await request.ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            try
            {
                var notConverted = converted.Text("notConverted");
                Assert.True(notConverted == "", notConverted);
                var whyNotCreate = converted.Text("whyNotCreate");
                Assert.True(whyNotCreate == "", whyNotCreate);
                var statement = converted.Text("statement");
                (await ConversionCalls.CreateAsync(app.Client, targetPlace, kind, statement)).ShouldBeCreated();
                foreach (var step in steps)
                {
                    await CheckAsync(to, "On the target", step.OnTarget, step.Expected, statement);
                }
            }
            catch (Exception ex)
            {
                answers.Reject(ex.Message);
                throw;
            }
            answers.Keep();
        }

        private static async Task CheckAsync(ConversionSide side, string where, string sql, string[] expected, string? statement = null)
        {
            List<string> actual;
            try
            {
                actual = await side.RunAsync(sql);
            }
            catch (Exception ex) when (ex is DbException or MongoException)
            {
                actual = [Error + ex.Message];
            }

            var matches = expected is [var wanted] && wanted.StartsWith(Error, StringComparison.Ordinal)
                ? actual is [var got] && got.StartsWith(Error, StringComparison.Ordinal) && got.Contains(wanted[Error.Length..], StringComparison.Ordinal)
                : actual.SequenceEqual(expected);
            if (!matches)
            {
                Assert.Fail($"{where}: {sql}\nExpected:\n{string.Join('\n', expected)}\nActual:\n{string.Join('\n', actual)}"
                    + (statement is null ? "" : $"\nThe created statement:\n{statement}"));
            }
        }
    }
}
