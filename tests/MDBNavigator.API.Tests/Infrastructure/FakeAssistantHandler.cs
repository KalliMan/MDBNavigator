using System.Net;
using System.Text;
using System.Text.Json;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // What the assistant sent to a provider.
    public sealed record AssistantRequestRecord(Uri Uri, string? Authorization, JsonElement Body)
    {
        public string Host => Uri.Host;

        // The user message of the chat request: the schema and the user's text.
        public string UserMessage => Body.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString() ?? "";
    }

    // Takes the place of the network for the AI providers: records every request and answers by host from a script
    // the test sets. Without a script, Primary and Secondary answer with one SQL block.
    public sealed class FakeAssistantHandler : HttpMessageHandler
    {
        public const string PrimaryHost = "primary.example.test";
        public const string SecondaryHost = "secondary.example.test";
        public const string DefaultAnswer = "```sql\nselect id, name from smoke_items;\n```\nLists the items.";

        private readonly object _lock = new();
        private readonly List<AssistantRequestRecord> _requests = [];
        private readonly Dictionary<string, Func<HttpResponseMessage>> _script = [];

        public IReadOnlyList<AssistantRequestRecord> Requests
        {
            get
            {
                lock (_lock)
                {
                    return _requests.ToList();
                }
            }
        }

        // Forgets the recorded requests and the script. Each test starts with this.
        public void Reset()
        {
            lock (_lock)
            {
                _requests.Clear();
                _script.Clear();
            }
        }

        // The reply is made for each request (a response can be read once).
        public void Answer(string host, Func<HttpResponseMessage> reply)
        {
            lock (_lock)
            {
                _script[host] = reply;
            }
        }

        public void Answer(string host, string content) => Answer(host, () => Completion(content));

        // A provider that can't be reached.
        public void Unreachable(string host) => Answer(host, () => throw new HttpRequestException("No route to host."));

        // finishReason: "stop" or "length"; null when the service says nothing about it.
        public static HttpResponseMessage Completion(string content, string? finishReason = null) => Json(HttpStatusCode.OK, new
        {
            choices = new[] { new { message = new { role = "assistant", content }, finish_reason = finishReason } },
            usage = new { prompt_tokens = 11, completion_tokens = 7 }
        });

        public static HttpResponseMessage Json(HttpStatusCode status, object body) => new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
            Func<HttpResponseMessage>? reply;
            lock (_lock)
            {
                _requests.Add(new AssistantRequestRecord(request.RequestUri!, request.Headers.Authorization?.ToString(), JsonDocument.Parse(body).RootElement.Clone()));
                _script.TryGetValue(request.RequestUri!.Host, out reply);
            }

            if (reply is not null)
            {
                return reply();
            }
            return request.RequestUri.Host is PrimaryHost or SecondaryHost
                ? Completion(DefaultAnswer)
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }
}
