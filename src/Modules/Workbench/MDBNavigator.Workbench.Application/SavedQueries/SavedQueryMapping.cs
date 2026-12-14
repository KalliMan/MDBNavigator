using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.Workbench.Domain;
using System.Text.RegularExpressions;

namespace MDBNavigator.Workbench.Application.SavedQueries
{
    // Turns the entity into the DTOs and the list's one-line preview. Trimming and checking the values is the entity's job.
    public static partial class SavedQueryMapping
    {
        // How much of the text the list shows.
        private const int PreviewLength = 200;

        [GeneratedRegex(@"\s+")]
        private static partial Regex Whitespace();

        public static ConflictException NameTaken(string name) => new($"A saved query named '{name.Trim()}' already exists.");

        public static SavedQueryDto ToDto(SavedQuery q) => new(q.Id, q.Name, q.Text, q.CreatedAtUtc, q.UpdatedAtUtc);

        public static SavedQuerySummaryDto ToSummary(SavedQuery q) => new(q.Id, q.Name, PreviewOf(q.Text), q.Text.Length, q.UpdatedAtUtc);

        // Every run of white space (line breaks, indentation) becomes one space, so the list can show it on one line.
        public static string PreviewOf(string text)
        {
            var oneLine = Whitespace().Replace(text, " ").Trim();
            if (oneLine.Length <= PreviewLength)
            {
                return oneLine;
            }

            // Not in the middle of a surrogate pair (an emoji would be cut into a broken character).
            var length = PreviewLength;
            if (char.IsHighSurrogate(oneLine[length - 1]))
            {
                length--;
            }
            return oneLine[..length];
        }
    }
}
