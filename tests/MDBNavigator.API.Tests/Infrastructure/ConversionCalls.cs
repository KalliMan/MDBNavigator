using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // Convert to…'s requests, and the fake AI answer that they need.
    internal static class ConversionCalls
    {
        public sealed record Place(string ConnectionId, string Database, string Schema, string Name);

        // The same object as the source unless a test says otherwise.
        public static object Body(Place source, Place target, string kind, bool replace = false) => new
        {
            sourceConnectionId = source.ConnectionId,
            sourceDatabase = source.Database,
            sourceSchema = source.Schema,
            sourceName = source.Name,
            kind,
            targetConnectionId = target.ConnectionId,
            targetDatabase = target.Database,
            targetSchema = target.Schema,
            targetName = target.Name,
            replace
        };

        // Create never reads the source, so any place will do for it.
        public static object CreateBody(Place target, string kind, string statement, bool replace = false) => new
        {
            sourceConnectionId = target.ConnectionId,
            sourceDatabase = target.Database,
            sourceSchema = target.Schema,
            sourceName = target.Name,
            kind,
            targetConnectionId = target.ConnectionId,
            targetDatabase = target.Database,
            targetSchema = target.Schema,
            targetName = target.Name,
            replace,
            statement
        };

        public static Task<JsonElement> CreateAsync(HttpClient client, Place target, string kind, string statement, bool replace = false)
            => PostAsync(client, "create", CreateBody(target, kind, statement, replace));

        public static void ShouldBeCreated(this JsonElement dto, string note = "")
        {
            Assert.True(dto.Text("status") == "Created", dto.Text("error"));
            Assert.Equal(note, dto.Text("note"));
        }

        // Nothing changed: no word about an old object that is gone.
        public static void ShouldHaveFailed(this JsonElement dto, string error)
        {
            Assert.Equal("Failed", dto.Text("status"));
            Assert.Contains(error, dto.Text("error"));
            Assert.Equal("", dto.Text("note"));
            Assert.Equal("", dto.Text("oldDefinition"));
        }

        public static async Task<JsonElement> PostAsync(HttpClient client, string route, object body)
            => await (await client.PostAsJsonAsync($"/api/objectConversion/{route}", body).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

        // An answer as the prompt asks for it, which the service says it finished.
        public static void Answer(FakeAssistantHandler handler, string statement, string? check = null)
            => handler.Answer(FakeAssistantHandler.PrimaryHost, () => FakeAssistantHandler.Completion(
                $"```sql\n{statement}\n```\nCHECKS:\n- {check ?? "None"}\nEND OF ANSWER", "stop"));

        public static string Text(this JsonElement dto, string name)
            => dto.GetProperty(name).ValueKind == JsonValueKind.Null ? "" : dto.GetProperty(name).GetString()!;

        public static string[] Checks(this JsonElement dto)
            => [.. dto.GetProperty("checks").EnumerateArray().Select(check => $"{check.GetProperty("kind").GetString()}: {check.GetProperty("text").GetString()}")];
    }
}
