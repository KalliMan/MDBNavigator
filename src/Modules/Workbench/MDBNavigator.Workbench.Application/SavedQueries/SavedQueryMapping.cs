using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.Workbench.Domain;
using System.Text.RegularExpressions;

namespace MDBNavigator.Workbench.Application.SavedQueries
{
    // One place that turns input into stored values (name trimmed, text as sent) and stored values into the DTOs.
    public static partial class SavedQueryMapping
    {
        [GeneratedRegex(@"\s+")]
        private static partial Regex Whitespace();

        public static string NormalizeName(string name) => name.Trim().ToUpperInvariant();

        public static ConflictException NameTaken(string name) => new($"A saved query named '{name.Trim()}' already exists.");

        // Sets everything the user controls and UpdatedAtUtc. Id, OwnerId and CreatedAtUtc are left alone. The text is
        // stored exactly as sent: leading and trailing blank lines are the user's.
        public static void Apply(SavedQueryInput input, SavedQuery target, DateTime nowUtc)
        {
            target.Name = input.Name.Trim();
            target.NormalizedName = NormalizeName(input.Name);
            target.Text = input.Text;
            target.UpdatedAtUtc = nowUtc;
        }

        public static SavedQueryDto ToDto(SavedQuery q) => new(q.Id, q.Name, q.Text, q.CreatedAtUtc, q.UpdatedAtUtc);

        public static SavedQuerySummaryDto ToSummary(SavedQuery q) => new(q.Id, q.Name, PreviewOf(q.Text), q.Text.Length, q.UpdatedAtUtc);

        // Every run of white space (line breaks, indentation) becomes one space, so the list can show it on one line.
        public static string PreviewOf(string text)
        {
            var oneLine = Whitespace().Replace(text, " ").Trim();
            if (oneLine.Length <= SavedQueryLimits.PreviewLength)
            {
                return oneLine;
            }

            // Not in the middle of a surrogate pair (an emoji would be cut into a broken character).
            var length = SavedQueryLimits.PreviewLength;
            if (char.IsHighSurrogate(oneLine[length - 1]))
            {
                length--;
            }
            return oneLine[..length];
        }
    }
}
