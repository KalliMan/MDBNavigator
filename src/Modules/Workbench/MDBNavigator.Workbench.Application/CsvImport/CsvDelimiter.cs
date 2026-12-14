namespace MDBNavigator.Workbench.Application.CsvImport
{
    // The candidates, in the order the detector prefers them on a tie.
    public enum CsvDelimiter
    {
        Comma,
        Semicolon,
        Tab,
        Pipe
    }

    public static class CsvDelimiters
    {
        public static char CharOf(CsvDelimiter delimiter) => delimiter switch
        {
            CsvDelimiter.Comma => ',',
            CsvDelimiter.Semicolon => ';',
            CsvDelimiter.Tab => '\t',
            CsvDelimiter.Pipe => '|',
            _ => throw new ArgumentOutOfRangeException(nameof(delimiter), delimiter, "Unknown delimiter."),
        };
    }
}
