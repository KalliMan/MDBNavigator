using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The recordings of the AI service's answers, without Docker, without a network and without changing an environment variable.
    public sealed class RecordedAnswersTests : IDisposable
    {
        private const string Answer = "```sql\nCREATE VIEW v AS SELECT 1\n```\nCHECKS:\n- None\nEND OF ANSWER";

        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("mdbnav-tests-recorded-");
        private readonly FakeAssistantHandler _network = new();

        public RecordedAnswersTests() => _network.Answer(FakeAssistantHandler.PrimaryHost, () => FakeAssistantHandler.Completion(Answer, "stop"));

        public void Dispose() => _folder.Delete(recursive: true);

        private string Recordings => Path.Combine(_folder.FullName, "Recordings");
        private string RecordTo => Path.Combine(_folder.FullName, "ai");

        private static object Chat(string system, string user) => new
        {
            model = "m1",
            messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } }
        };

        private static string[] Prompt(string system, string user) => AnswerRecording.PromptOf(JsonSerializer.SerializeToElement(Chat(system, user)));

        private static AnswerRecording Recording(string[] prompt) => new("one", "2027-01-03", "m1", "stop", 11, 7, prompt, Answer.Split('\n'));

        private RecordedAnswers Answers(string mode = "")
        {
            var answers = new RecordedAnswers(_network, Recordings, mode, mode == "" ? null : RecordTo);
            answers.Use("one");
            return answers;
        }

        private static async Task<HttpResponseMessage> AskAsync(RecordedAnswers answers, string user = "Definition:\nSELECT 1")
        {
            using var invoker = new HttpMessageInvoker(answers, disposeHandler: false);
            using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{FakeAssistantHandler.PrimaryHost}/v1/chat/completions")
            {
                Content = JsonContent.Create(Chat("Convert it.", user))
            };
            return await invoker.SendAsync(request, CancellationToken.None);
        }

        private static async Task<string> ContentAsync(HttpResponseMessage response)
            => (await response.JsonAsync()).GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()!;

        [Fact]
        public void The_same_prompt_with_other_line_ends_and_versions_matches()
        {
            var recorded = Recording(Prompt("From MariaDB 11.8 for Oracle Database 23.", "SQLite 3.50 and MySQL 8.4,\nMongoDB 8.0"));

            Assert.Null(recorded.DifferenceTo(Prompt("From MariaDB 12.1 for Oracle Database 26.", "SQLite 3.51 and MySQL 9,\r\nMongoDB 8.2")));
            Assert.Equal(["From MariaDB for Oracle Database.", "", "SQLite and MySQL,", "MongoDB"], recorded.Prompt);
            // Only the servers' versions.
            Assert.NotNull(recorded.DifferenceTo(Prompt("From MariaDB 11.8 for Oracle Database 23.", "SQLite 3.50 and MySQL 8.4,\nMongoDB 8.0 at 2")));
        }

        [Fact]
        public void A_changed_line_is_named()
        {
            var recorded = Recording(["a", "b", "c"]);

            Assert.Equal("line 2: recorded \"b\", now \"x\"", recorded.DifferenceTo(["a", "x", "c"]));
            Assert.Equal("line 3: recorded \"c\", now no such line", recorded.DifferenceTo(["a", "b"]));
            Assert.Equal("line 4: recorded no such line, now \"d\"", recorded.DifferenceTo(["a", "b", "c", "d"]));
            Assert.Equal($"line 1: recorded \"a\", now \"{new string('y', 200)}\"", recorded.DifferenceTo([new string('y', 300), "b", "c"]));
        }

        [Fact]
        public async Task A_recorded_answer_is_given_back_and_nothing_is_written()
        {
            Recording(Prompt("Convert it.", "Definition:\nSELECT 1")).Write(Recordings);
            var answers = Answers();

            var response = await AskAsync(answers, "Definition:\r\nSELECT 1");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(Answer, await ContentAsync(response));
            Assert.Null(answers.Problem);
            answers.Keep();
            answers.Reject("why");
            Assert.False(Directory.Exists(RecordTo));
            Assert.Empty(_network.Requests);
        }

        [Fact]
        public async Task A_missing_recording_and_a_changed_prompt_are_said_and_nothing_is_asked()
        {
            var answers = Answers();

            Assert.Equal(HttpStatusCode.InternalServerError, (await AskAsync(answers)).StatusCode);
            Assert.Equal("There is no recorded answer for one. Record it: see CONTRIBUTING.md, \"Recorded AI answers\".", answers.Problem);

            Recording(Prompt("Convert it.", "Definition:\nSELECT 1")).Write(Recordings);
            answers.Use("one");
            Assert.Null(answers.Problem);
            Assert.Equal(HttpStatusCode.InternalServerError, (await AskAsync(answers, "Definition:\nSELECT 2")).StatusCode);
            Assert.Equal("The prompt of one changed since its answer was recorded (line 4: recorded \"SELECT 1\", now \"SELECT 2\"). "
                + "Record it again: see CONTRIBUTING.md, \"Recorded AI answers\".", answers.Problem);
            Assert.Empty(_network.Requests);
        }

        [Fact]
        public void A_written_recording_reads_back_the_same()
        {
            var written = Recording(["<a> \"b\" 'c'", "", "Größe"]) with { FinishReason = null };

            written.Write(Recordings);
            var read = AnswerRecording.Read(Recordings, "one")!;

            Assert.Equal(written with { Prompt = read.Prompt, Answer = read.Answer }, read);
            Assert.Equal(written.Prompt, read.Prompt);
            Assert.Equal(written.Answer, read.Answer);
            Assert.Null(AnswerRecording.Read(Recordings, "another"));
            var bytes = File.ReadAllBytes(Path.Combine(Recordings, "one.json"));
            Assert.Equal((byte)'{', bytes[0]);
            Assert.DoesNotContain((byte)'\r', bytes);
            Assert.Contains("\"<a> \\\"b\\\" 'c'\"", System.Text.Encoding.UTF8.GetString(bytes));
        }

        [Fact]
        public async Task A_new_answer_is_written_as_the_test_judges_it()
        {
            var answers = Answers("changed");

            Assert.Equal(Answer, await ContentAsync(await AskAsync(answers)));
            Assert.Null(answers.Problem);
            // Not before the test is over.
            Assert.False(Directory.Exists(Path.Combine(RecordTo, "recordings")));
            answers.Keep();

            var kept = AnswerRecording.Read(Path.Combine(RecordTo, "recordings"), "one")!;
            Assert.Equal(("one", "m1", "stop", 11, 7), (kept.Name, kept.Model, kept.FinishReason, kept.PromptTokens, kept.CompletionTokens));
            Assert.Equal(Prompt("Convert it.", "Definition:\nSELECT 1"), kept.Prompt);
            Assert.Equal(Answer.Split('\n'), kept.Answer);
            Assert.DoesNotContain(FakeAssistantHandler.PrimaryHost, File.ReadAllText(Path.Combine(RecordTo, "recordings", "one.json")));

            answers.Use("two");
            await AskAsync(answers);
            answers.Reject("It gave other rows.");
            Assert.NotNull(AnswerRecording.Read(Path.Combine(RecordTo, "failed"), "two"));
            Assert.Equal("It gave other rows.", File.ReadAllText(Path.Combine(RecordTo, "failed", "two.txt")));
            Assert.Equal(["one", "two"], File.ReadAllLines(Path.Combine(RecordTo, "calls.txt")));
        }

        [Fact]
        public async Task Changed_asks_only_when_the_prompt_changed_and_all_always()
        {
            Recording(Prompt("Convert it.", "Definition:\nSELECT 1")).Write(Recordings);

            await AskAsync(Answers("changed"));
            Assert.Empty(_network.Requests);
            await AskAsync(Answers("changed"), "Definition:\nSELECT 2");
            await AskAsync(Answers("all"));
            Assert.Equal(2, _network.Requests.Count);
        }

        [Fact]
        public async Task A_refusal_of_the_service_is_said()
        {
            _network.Answer(FakeAssistantHandler.PrimaryHost, () => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
            var answers = Answers("changed");

            Assert.Equal(HttpStatusCode.TooManyRequests, (await AskAsync(answers)).StatusCode);
            Assert.Equal("The AI service answered HTTP 429 for one.", answers.Problem);
        }

        [Fact]
        public async Task At_the_limit_of_calls_nothing_is_sent()
        {
            Directory.CreateDirectory(RecordTo);
            File.WriteAllLines(Path.Combine(RecordTo, "calls.txt"), Enumerable.Repeat("other", RecordedAnswers.MaxCalls - 1));
            var answers = Answers("all");

            await AskAsync(answers);
            Assert.Single(_network.Requests);
            Assert.Equal(HttpStatusCode.InternalServerError, (await AskAsync(answers)).StatusCode);
            Assert.Equal("The limit of 15 calls is reached, so one wasn't asked.", answers.Problem);
            Assert.Single(_network.Requests);
            Assert.Equal(RecordedAnswers.MaxCalls, File.ReadAllLines(Path.Combine(RecordTo, "calls.txt")).Length);
        }

        [Fact]
        public void Only_changed_all_or_nothing_say_how_to_record()
        {
            Assert.Equal("", RecordedAnswers.ModeOf(null));
            Assert.Equal("", RecordedAnswers.ModeOf(""));
            Assert.Equal("changed", RecordedAnswers.ModeOf("changed"));
            Assert.Equal("all", RecordedAnswers.ModeOf("all"));
            Assert.Throws<InvalidOperationException>(() => RecordedAnswers.ModeOf("yes"));
            Assert.Throws<InvalidOperationException>(() => new RecordedAnswers(_network, Recordings, "all", recordTo: null));
        }
    }
}
