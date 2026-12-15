using MDBNavigator.Providers.Abstractions.TableImport;
using MDBNavigator.Workbench.Application.CsvImport.PreviewCsv;

namespace MDBNavigator.Workbench.Application.CsvImport
{
    // Data row number (1-based, as COPY counts) -> file line. Stores only the rows where the offset changes, so memory
    // grows with blank lines and multi-line values, not with the row count: a million plain rows cost one entry.
    public sealed class CsvLineMap
    {
        // The first row of each stretch and the offset (line minus row) that holds from it on.
        private readonly List<long> _rows = [];
        private readonly List<long> _offsets = [];

        // Rows in increasing order.
        public void Add(long row, long line)
        {
            var offset = line - row;
            if (_offsets.Count == 0 || _offsets[^1] != offset)
            {
                _rows.Add(row);
                _offsets.Add(offset);
            }
        }

        // A row never added: the offset of the nearest row before it applies (the last known offset after the last row).
        // Nothing added at all: the row is its own line.
        public long LineOf(long row)
        {
            var index = _rows.BinarySearch(row);
            if (index < 0)
            {
                index = ~index - 1;
            }
            return index < 0 ? row + (_offsets.Count > 0 ? _offsets[0] : 0) : row + _offsets[index];
        }

        // What the database says about a row, with the place in front as the user can find it in their editor: the database
        // counts data rows. The provider's message leaves out its own place when it named the row, so the user sees one line
        // number, not two that differ.
        public CsvFormatException Explain(TableImportFailedException ex)
        {
            long? line = ex.Row is { } row ? LineOf(row) : null;
            var place = line is null ? null : ex.Column is null ? $"Line {line}: " : $"Line {line}, column {ex.Column}: ";
            return new CsvFormatException(place + ex.Message, line, ex.Value is null ? null : PreviewCsvHandler.Cut(ex.Value));
        }
    }
}
