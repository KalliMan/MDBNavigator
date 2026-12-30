using MDBNavigator.Workbench.Application.Assistant;

namespace MDBNavigator.Workbench.Application.ObjectConversion
{
    // IsComplete: the whole answer is here. Statement: the first closed code block; null when there is none.
    public sealed record ConversionAnswer(bool IsComplete, string? Statement, IReadOnlyList<string> Checks);

    public static class ConversionAnswerParser
    {
        private const string LastLine = "END OF ANSWER";

        public static ConversionAnswer Parse(AssistantCompletion completion)
        {
            var content = AssistantAnswerParser.ThinkSpan().Replace(completion.Content, "")
                // Blanks that models like and databases don't, as cleanAnswerText in the UI.
                .Replace((char)0x202F, ' ').Replace((char)0x00A0, ' ').Replace((char)0x2007, ' ')
                .Trim();
            var isComplete = !completion.CutOff && (completion.IsFinished || content.Split('\n')[^1].Trim() == LastLine);

            var block = AssistantAnswerParser.FencedBlock().Match(content);
            var statement = block.Success ? block.Groups[1].Value.Trim() : "";
            var rest = block.Success ? content[(block.Index + block.Length)..] : content;
            var checks = rest.Split('\n')
                .Select(line => line.TrimEnd())
                .Where(line => line.StartsWith("- ", StringComparison.Ordinal))
                .Select(line => line[2..].Trim())
                .Where(line => line.Length > 0 && !string.Equals(line.TrimEnd('.'), "None", StringComparison.OrdinalIgnoreCase))
                .Take(ConversionLimits.MaxChecks)
                .Select(Cut)
                .ToList();

            return new ConversionAnswer(isComplete, statement.Length == 0 ? null : statement, checks);
        }

        private static string Cut(string line)
        {
            if (line.Length <= ConversionLimits.CheckMaxLength)
            {
                return line;
            }
            // Not between the two halves of one character.
            var length = char.IsHighSurrogate(line[ConversionLimits.CheckMaxLength - 1]) ? ConversionLimits.CheckMaxLength - 1 : ConversionLimits.CheckMaxLength;
            return line[..length];
        }
    }
}
