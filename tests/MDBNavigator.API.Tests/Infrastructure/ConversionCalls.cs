using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // Convert to…'s two requests, and the fake AI answer that they need.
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
