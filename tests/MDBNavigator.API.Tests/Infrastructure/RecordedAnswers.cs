using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // Takes the place of the AI service's network for the tests of recorded conversions: it answers from the recording. Only when MDBNAV_AI_RECORD is set,
    // as in the workflow record-ai-answers.yml, it asks the service, and writes the answer once the test knows whether it was any good.
    //
    // Nothing is thrown from SendAsync but what the network throws: the app's client would turn it into an answer that hides the reason, so the reason is
    // Problem. No message has the service's address or the key.
    internal sealed class RecordedAnswers : HttpMessageHandler
    {
        // In one recording, over both processes of the workflow.
        public const int MaxCalls = 15;

        private const string ModeVariable = "MDBNAV_AI_RECORD";
        private const string UrlVariable = "MDBNAV_AI_CLOUDFLARE_URL";
        private const string TokenVariable = "MDBNAV_AI_CLOUDFLARE_TOKEN";
        private const string FolderVariable = "MDBNAV_AI_RECORD_DIR";
        private const string Model = "@cf/openai/gpt-oss-120b";

        private static readonly object CallsLock = new();
        private static readonly HttpMessageHandler Network = new SocketsHttpHandler();

        private readonly HttpMessageInvoker _network;
        private readonly string _recordings;
        // "": use the recordings only; "changed" or "all".
        private readonly string _mode;
        private readonly string? _recordTo;
        private string _name = "";
        // The answer that came from the service for _name; null when it came from a recording, or not at all.
        private AnswerRecording? _new;

        public RecordedAnswers()
            : this(Network, AnswerRecording.FolderOfTests, ModeOf(Environment.GetEnvironmentVariable(ModeVariable)), Environment.GetEnvironmentVariable(FolderVariable))
        {
        }

        // For the unit tests, which change no environment variable and reach no network. recordings: where the recordings are read. recordTo: where new
        // answers and the count of calls go.
        internal RecordedAnswers(HttpMessageHandler network, string recordings, string mode, string? recordTo)
        {
            if (mode != "" && string.IsNullOrEmpty(recordTo))
            {
                throw new InvalidOperationException($"Recording needs {FolderVariable}.");
            }
            _network = new HttpMessageInvoker(network, disposeHandler: false);
            _recordings = recordings;
            _mode = mode;
            _recordTo = recordTo;
        }

        public static bool IsRecording => ModeOf(Environment.GetEnvironmentVariable(ModeVariable)) != "";

        // Why there was no usable answer, for the test's message.
        public string? Problem { get; private set; }

        internal static string ModeOf(string? value) => value switch
        {
            null or "" => "",
            "changed" or "all" => value,
            _ => throw new InvalidOperationException($"{ModeVariable} is \"changed\", \"all\" or empty, not \"{value}\".")
        };

        // The app's Assistant settings: the demo's provider when recording, otherwise one that doesn't exist.
        public static IReadOnlyDictionary<string, string> AppSettings()
        {
            var settings = new Dictionary<string, string> { ["RateLimiting:AssistantRequestsPerMinute"] = "10000" };
            if (IsRecording)
            {
                Needed(FolderVariable);
                settings["Assistant:Providers:0:Name"] = "Cloudflare Workers AI";
                settings["Assistant:Providers:0:BaseUrl"] = Needed(UrlVariable);
                settings["Assistant:Providers:0:ApiKey"] = Needed(TokenVariable);
                settings["Assistant:Providers:0:Model"] = Model;
                settings["Assistant:Providers:0:ReasoningEffort"] = "low";
            }
            else
            {
                settings["Assistant:Providers:0:Name"] = "Recorded";
                settings["Assistant:Providers:0:BaseUrl"] = "https://recorded.example.test/v1";
                settings["Assistant:Providers:0:Model"] = "recorded";
            }
            return settings;
        }

        private static string Needed(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Recording needs {variable}.");

        // The conversion that is asked next.
        public void Use(string name)
        {
            _name = name;
            Problem = null;
            _new = null;
        }

        // The test passed: a new answer becomes a recording.
        public void Keep() => _new?.Write(Path.Combine(_recordTo!, "recordings"));

        // It failed: a new answer is kept aside with the reason, so that it can be looked at, and the next recording asks again.
        public void Reject(string why)
        {
            if (_new is null)
            {
                return;
            }
            var failed = Path.Combine(_recordTo!, "failed");
            _new.Write(failed);
            File.WriteAllText(Path.Combine(failed, _name + ".txt"), why);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
            using var chat = JsonDocument.Parse(body);
            var prompt = AnswerRecording.PromptOf(chat.RootElement);

            AnswerRecording? recording;
            try
            {
                recording = AnswerRecording.Read(_recordings, _name);
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                return Refuse($"The recording of {_name} can't be read: {ex.Message}");
            }
            var difference = recording?.DifferenceTo(prompt);
            if (recording is not null && difference is null && _mode != "all")
            {
                return Completion(recording);
            }
            if (_mode == "")
            {
                return Refuse(recording is null
                    ? $"There is no recorded answer for {_name}. Record it: see CONTRIBUTING.md, \"Recorded AI answers\"."
                    : $"The prompt of {_name} changed since its answer was recorded ({difference}). Record it again: see CONTRIBUTING.md, \"Recorded AI answers\".");
            }

            try
            {
                if (!CountCall())
                {
                    return Refuse($"The limit of {MaxCalls} calls is reached, so {_name} wasn't asked.");
                }
            }
            catch (IOException ex)
            {
                return Refuse($"The calls can't be counted, so {_name} wasn't asked: {ex.Message}");
            }

            var response = await _network.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                Problem = $"The AI service answered HTTP {(int)response.StatusCode} for {_name}.";
                return response;
            }
            var answer = await response.Content.ReadAsStringAsync(cancellationToken);
            _new = Recorded(chat.RootElement.GetProperty("model").GetString()!, prompt, answer);
            return new HttpResponseMessage(response.StatusCode) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }

        private HttpResponseMessage Refuse(string problem)
        {
            Problem = problem;
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        }

        // Before the call, so that one without an answer counts too. A file, not a field, because the workflow runs the tests in two processes.
        private bool CountCall()
        {
            lock (CallsLock)
            {
                Directory.CreateDirectory(_recordTo!);
                var calls = Path.Combine(_recordTo!, "calls.txt");
                if (File.Exists(calls) && File.ReadAllLines(calls).Length >= MaxCalls)
                {
                    return false;
                }
                File.AppendAllText(calls, _name + "\n");
                return true;
            }
        }

        private static HttpResponseMessage Completion(AnswerRecording recording)
            => FakeAssistantHandler.Completion(string.Join('\n', recording.Answer), recording.FinishReason);

        // Null when the response has no answer to keep; the app says what is wrong with it.
        private AnswerRecording? Recorded(string model, string[] prompt, string response)
        {
            try
            {
                using var json = JsonDocument.Parse(response);
                var choice = json.RootElement.GetProperty("choices")[0];
                var content = choice.GetProperty("message").TryGetProperty("content", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString()! : "";
                var finishReason = choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String ? reason.GetString() : null;
                return new AnswerRecording(_name, DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), model, finishReason,
                    Tokens(json.RootElement, "prompt_tokens"), Tokens(json.RootElement, "completion_tokens"), prompt, content.ReplaceLineEndings("\n").Split('\n'));
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
            {
                return null;
            }
        }

        private static int Tokens(JsonElement response, string name)
            => response.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : 0;
    }
}
