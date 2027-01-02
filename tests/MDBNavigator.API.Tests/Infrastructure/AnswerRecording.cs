using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // The file of one recorded answer of the AI service: Recordings/<name>.json, with the prompt it answered. Never the service's address (Cloudflare's
    // has the account's id), a header or the raw response. The texts are lines, so a diff can be read.
    internal sealed record AnswerRecording(string Name, string RecordedOn, string Model, string? FinishReason, int PromptTokens, int CompletionTokens,
        string[] Prompt, string[] Answer)
    {
        private const int ShownLength = 200;

        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            // So quotes and "<" stay readable in a diff.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = true,
            NewLine = "\n"
        };

        public static string FolderOfTests => Path.Combine(AppContext.BaseDirectory, "Recordings");

        private static string PathOf(string folder, string name) => Path.Combine(folder, name + ".json");

        // Null: no such file.
        public static AnswerRecording? Read(string folder, string name)
        {
            var path = PathOf(folder, name);
            return File.Exists(path) ? JsonSerializer.Deserialize<AnswerRecording>(File.ReadAllText(path), Options) : null;
        }

        public void Write(string folder)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(PathOf(folder, Name), JsonSerializer.Serialize(this, Options) + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        // The lines of the system message, an empty one and the user's, from a chat request. Without the servers' versions, so that an update of an image or
        // of SQLite's library doesn't make a recording old.
        public static string[] PromptOf(JsonElement chatRequest)
        {
            var messages = chatRequest.GetProperty("messages");
            var text = (messages[0].GetProperty("content").GetString() + "\n\n" + messages[1].GetProperty("content").GetString()).Replace("\r\n", "\n");
            return Regex.Replace(text, @"\b(MySQL|MariaDB|MongoDB|SQLite|Oracle Database) \d+(\.\d+)*", "$1").Split('\n');
        }

        // Null: the same. Otherwise the first line that differs.
        public string? DifferenceTo(string[] prompt)
        {
            for (var i = 0; i < Math.Max(Prompt.Length, prompt.Length); i++)
            {
                var recorded = i < Prompt.Length ? Prompt[i] : null;
                var now = i < prompt.Length ? prompt[i] : null;
                if (recorded != now)
                {
                    return $"line {i + 1}: recorded {Shown(recorded)}, now {Shown(now)}";
                }
            }
            return null;
        }

        private static string Shown(string? line)
            => line is null ? "no such line" : $"\"{(line.Length > ShownLength ? line[..ShownLength] : line)}\"";
    }
}
