namespace MDBNavigator.Providers.MongoDb
{
    internal enum MongoTokenKind
    {
        // The end of the statement (or of the script, for the splitter).
        End,
        // One character: a bracket, a comma, an operator, or something that belongs nowhere.
        Mark,
        // A bare word: letters, digits, _ and $, not beginning with a digit.
        Name,
        // Begins like a number. Whether it is one, MongoNumbers says.
        Number,
        // "…" or '…'.
        Text,
        // /…/flags
        Regex,
        // `…`, closed or not: never read, but a ; or a bracket in it is none of ours.
        Template,
        // These three lack their end. They reach to the end of the line, the comment to the end of the script.
        UnclosedText,
        UnclosedRegex,
        UnclosedComment
    }

    // Start and End are indexes into the script; End is exclusive.
    // Mark: the character of a Mark, otherwise U+0000.
    // AfterLineEnd: a line ended between the token before it and this one (inside a comment too, as in JavaScript).
    internal readonly record struct MongoToken(MongoTokenKind Kind, int Start, int End, char Mark = '\0', bool AfterLineEnd = false)
    {
        internal bool Is(char mark) => Kind == MongoTokenKind.Mark && Mark == mark;
    }
}
