using System.Text;

namespace MDBNavigator.API.DTOs
{
    // Body of POST and PUT api/savedQueries. The text is kept as sent.
    public record SavedQueryRequest
    {
        public required string Name { get; init; }
        public required string Text { get; init; }

        // Keeps the text out of ToString() (logs, exception messages, debugger output): a query may hold secrets.
        protected virtual bool PrintMembers(StringBuilder builder)
        {
            builder.Append($"Name = {Name}, Text = ***");
            return true;
        }
    }
}
