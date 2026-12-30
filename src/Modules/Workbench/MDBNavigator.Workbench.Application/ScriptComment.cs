namespace MDBNavigator.Workbench.Application
{
    // What goes into a comment of a script that the app writes.
    public static class ScriptComment
    {
        // A name can have a line break in it, and what follows would then be run. Which characters end a line differs by server, so
        // none of the possible ones stays. As InComment of the providers, which is their own.
        public static string Of(string text)
            => string.Create(text.Length, text, static (span, source) =>
            {
                for (var i = 0; i < span.Length; i++)
                {
                    span[i] = char.IsControl(source[i]) || source[i] is (char)0x2028 or (char)0x2029 ? ' ' : source[i];
                }
            });
    }
}
