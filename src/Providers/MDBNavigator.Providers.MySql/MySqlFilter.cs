using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.MySql
{
    // Checks the Edit Data tab's filter before it is put between WHERE ( and ). The driver lets one command hold several
    // statements, so a ; outside strings and comments could end the SELECT and start another. A filter whose brackets match, and
    // whose quotes and comments are closed, can't leave the brackets it stands in either: UNION, INTO or a second statement would
    // have to come after a ) of its own. MySqlScriptSplitter reads it, by the rules the server reads it with: the session's
    // sql_mode, read in the same session just before, decides about backslashes and double quotes.
    // An executable comment (/*! … */) is SQL to one server version and a comment to another, so the splitter's reading might
    // not be the server's: refused, as for Explain. A DELIMITER line would be taken off by the splitter but sent to the server.
    internal static class MySqlFilter
    {
        internal const string SemicolonMessage = "The filter must be one condition, without a semicolon.";
        internal const string BracketsMessage = "The filter's brackets don't match, or a quote or a comment in it isn't closed.";
        internal const string ExecutableCommentMessage = "The filter can't have an executable comment (/*! … */), which can hide SQL of another kind.";
        internal const string DelimiterMessage = "The filter can't have a DELIMITER line.";
        internal const string OnlyCommentMessage = "The filter is only a comment. Write a condition, or leave the filter empty.";
        internal const string NulMessage = "The filter has a character that can't be sent (NUL).";

        // What is wrong with the filter, for the user; null when it can be used. filter: trimmed, not empty.
        internal static string? Problem(string filter, MySqlScriptRules rules)
        {
            if (filter.Contains('\0'))
            {
                return NulMessage;
            }

            IReadOnlyList<MySqlStatement> statements;
            try
            {
                statements = MySqlScriptSplitter.Split(filter, rules);
            }
            catch (InvalidScriptException)
            {
                // Only a DELIMITER line the splitter can't read throws.
                return DelimiterMessage;
            }

            if (statements.Count == 0)
            {
                // A condition that begins with the word (a column of that name) reads as such a line too.
                return filter.StartsWith("DELIMITER", StringComparison.OrdinalIgnoreCase) ? DelimiterMessage : OnlyCommentMessage;
            }
            if (statements.Count > 1 || statements[0].HasSemicolon || statements[0].EndedBySemicolon)
            {
                return SemicolonMessage;
            }
            var statement = statements[0];
            // The statement starts after what the splitter took off the front: only a DELIMITER line, since the filter is trimmed.
            if (statement.Offset > 0)
            {
                return DelimiterMessage;
            }
            if (statement.HasExecutableComment)
            {
                return ExecutableCommentMessage;
            }
            return statement.BracketsMatch ? null : BracketsMessage;
        }
    }
}
