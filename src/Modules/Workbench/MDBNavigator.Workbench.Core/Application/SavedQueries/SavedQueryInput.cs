namespace MDBNavigator.Workbench.Application.SavedQueries
{
    // What the user enters for a saved query, as received (not trimmed yet): used by create and update.
    // The text is a query the user may have typed secrets into: it must never be logged, and this record's ToString()
    // (which logging and exception messages use) leaves it out.
    public record SavedQueryInput(string Name, string Text)
    {
        protected virtual bool PrintMembers(System.Text.StringBuilder builder)
        {
            builder.Append($"Name = {Name}, Text = ***");
            return true;
        }
    }
}
