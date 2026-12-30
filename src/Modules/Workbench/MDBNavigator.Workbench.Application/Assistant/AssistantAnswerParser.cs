using System.Text.RegularExpressions;

namespace MDBNavigator.Workbench.Application.Assistant
{
    // Splits a model's answer into prose and the SQL it proposes.
    public static partial class AssistantAnswerParser
    {
        // Some models put their reasoning into the content, between think tags.
        [GeneratedRegex(@"<think>.*?</think>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        internal static partial Regex ThinkSpan();

        // A fenced block: ```sql, ```postgresql, any other language word, or none. A language word must end its line,
        // so "```select 1```" is a bare fence around "select 1". Unclosed fences (an answer cut by the token limit) don't match.
        [GeneratedRegex(@"```(?:[A-Za-z][\w+-]*[ \t]*\r?\n|[ \t]*\r?\n?)(.*?)```", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
        internal static partial Regex FencedBlock();

        [GeneratedRegex(@"(\r?\n){3,}")]
        private static partial Regex BlankLines();

        // Explain: the whole answer is the text. Write, Fix and ExplainPlan: the first fenced block is the SQL (null
        // when there is none or it is empty), and the text is the rest.
        public static (string Text, string? Sql) Parse(AssistantTask task, string content)
        {
            content = ThinkSpan().Replace(content, "").Trim();
            if (task == AssistantTask.Explain)
            {
                return (content, null);
            }

            var block = FencedBlock().Match(content);
            if (!block.Success)
            {
                return (content, null);
            }

            var sql = block.Groups[1].Value.Trim();
            var text = BlankLines().Replace(content.Remove(block.Index, block.Length), "\n\n").Trim();
            return (text, sql.Length == 0 ? null : sql);
        }
    }
}
