using System.Globalization;
using System.Runtime.CompilerServices;

namespace MDBNavigator.Workbench.Application.CsvImport
{
    public static class CsvImportRows
    {
        // The rows to write, as the options pick them: the header skipped, the chosen file columns in the options' order,
        // "" as null when EmptyAsNull. Calls lines.Add(row, reader.RecordLine) for each row, so a database error that names
        // a data row can be turned back into a file line. Every record must have as many fields as the first one.
        public static async IAsyncEnumerable<string?[]> ReadAsync(CsvRecordReader reader, CsvImportOptions options, CsvLineMap lines,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            var sources = options.Columns.Select(c => c.Source).ToArray();
            int? width = null;
            var header = options.HasHeader;
            long row = 0;

            while (await reader.ReadAsync(ct) is { } record)
            {
                if (width is null)
                {
                    width = record.Length;
                    CheckWidth(record.Length);
                    foreach (var source in sources)
                    {
                        if (source >= record.Length)
                        {
                            throw new CsvFormatException($"The file has {record.Length} columns, but column {source + 1} was chosen.", null);
                        }
                    }
                }
                else if (record.Length != width)
                {
                    throw WrongWidth(reader.RecordLine, record.Length, width.Value);
                }

                if (header)
                {
                    header = false;
                    continue;
                }

                row++;
                lines.Add(row, reader.RecordLine);

                var values = new string?[sources.Length];
                for (var i = 0; i < sources.Length; i++)
                {
                    var value = record[sources[i]];
                    values[i] = options.EmptyAsNull && value.Length == 0 ? null : value;
                }
                yield return values;
            }
        }

        // A file wider than a table can be.
        internal static void CheckWidth(int width)
        {
            if (width > CsvImportLimits.MaxColumns)
            {
                throw new CsvFormatException(
                    $"The file has {width} columns; a table can have at most {CsvImportLimits.MaxColumns.ToString("N0", CultureInfo.InvariantCulture)}.", null);
            }
        }

        internal static CsvFormatException WrongWidth(long line, int count, int width)
            => new($"Line {line} has {count} values; the first line has {width}.", line);
    }
}
