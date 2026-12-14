namespace MDBNavigator.Workbench.Application.CsvImport
{
    public static class CsvDelimiterDetector
    {
        // How many records of the sample are looked at.
        private const int RecordsToCheck = 20;

        // The first 20 records are parsed with each candidate. One whose records all have the same number of fields, more
        // than one, qualifies. Among those the most fields wins, and a tie goes to the earlier candidate in the enum's
        // order (comma, semicolon, tab, pipe). When none qualifies: comma. A candidate that can't parse the records at all
        // (a quote in the wrong place) doesn't qualify.
        public static async Task<CsvDelimiter> DetectAsync(string sample, bool isCut, CancellationToken ct = default)
        {
            var best = CsvDelimiter.Comma;
            var bestFields = 0;

            foreach (var candidate in Enum.GetValues<CsvDelimiter>())
            {
                var fields = await FieldsPerRecordAsync(sample, candidate, isCut, ct);
                if (fields > bestFields)
                {
                    best = candidate;
                    bestFields = fields;
                }
            }
            return best;
        }

        // The number of fields every checked record has; 0 when they differ, there are none, or there is only one field.
        private static async Task<int> FieldsPerRecordAsync(string sample, CsvDelimiter delimiter, bool isCut, CancellationToken ct)
        {
            using var text = new StringReader(sample);
            var reader = new CsvRecordReader(text, CsvDelimiters.CharOf(delimiter), isCut);
            var width = -1;
            try
            {
                for (var i = 0; i < RecordsToCheck; i++)
                {
                    var record = await reader.ReadAsync(ct);
                    if (record is null)
                    {
                        break;
                    }
                    if (width >= 0 && record.Length != width)
                    {
                        return 0;
                    }
                    width = record.Length;
                }
            }
            catch (CsvFormatException)
            {
                return 0;
            }
            return width > 1 ? width : 0;
        }
    }
}
