using MDBNavigator.SharedKernel.Messaging;
using System.Text;

namespace MDBNavigator.Workbench.Application.CsvImport.PreviewCsv
{
    // Parses the start of a file and says what it looks like: the delimiter, suggested column names and types, the first
    // rows. No database is used. FileName only suggests a table name. Delimiter null: detect it. The file's content and
    // name are the user's data: never logged.
    public record PreviewCsvQuery(string? FileName, CsvDelimiter? Delimiter, bool HasHeader, bool SampleIsWholeFile, Stream Sample)
        : IQuery<CsvPreviewDto>;

    public class PreviewCsvHandler : IQueryHandler<PreviewCsvQuery, CsvPreviewDto>
    {
        public async Task<CsvPreviewDto> Handle(PreviewCsvQuery query, CancellationToken cancellationToken)
        {
            // The whole sample is read as text first (it is at most about 1 MB), so the detector and the parser see the
            // same text.
            string text;
            try
            {
                using var reader = CsvText.OpenReader(query.Sample);
                text = await reader.ReadToEndAsync(cancellationToken);
            }
            catch (DecoderFallbackException)
            {
                throw new CsvFormatException("The file is not UTF-8 text. Save it as UTF-8 (in Excel: CSV UTF-8) and try again.", null);
            }

            if (text.Length > 0 && text[0] == CsvText.ByteOrderMark)
            {
                text = text[1..];
            }
            if (text.Length == 0)
            {
                throw new CsvFormatException("The file is empty.", null);
            }

            var isCut = !query.SampleIsWholeFile;
            var delimiter = query.Delimiter ?? await CsvDelimiterDetector.DetectAsync(text, isCut, cancellationToken);

            var records = new List<string[]>();
            var parser = new CsvRecordReader(new StringReader(text), CsvDelimiters.CharOf(delimiter), isCut);
            while (await parser.ReadAsync(cancellationToken) is { } record)
            {
                if (records.Count == 0)
                {
                    CsvImportRows.CheckWidth(record.Length);
                }
                else if (record.Length != records[0].Length)
                {
                    // Shown now, so the user sees the problem before choosing anything.
                    throw CsvImportRows.WrongWidth(parser.RecordLine, record.Length, records[0].Length);
                }
                records.Add(record);
            }

            if (records.Count == 0)
            {
                throw new CsvFormatException("The file is empty.", null);
            }

            var width = records[0].Length;
            var headers = query.HasHeader ? records[0] : null;
            var data = query.HasHeader ? records.Skip(1).ToList() : records;
            var names = CsvColumnNames.Suggest(headers ?? new string?[width]);

            var columns = Enumerable.Range(0, width).Select(i =>
            {
                var type = CsvTypeGuesser.Guess(data.Select(r => r[i]));
                return new CsvPreviewColumnDto
                {
                    Header = headers is null || headers[i].Length == 0 ? null : headers[i],
                    Name = names[i],
                    Type = type.ToString(),
                    Sample = data.Select(r => r[i]).FirstOrDefault(v => v.Length > 0) is { } sample ? Cut(sample) : null,
                    IsSafeNumber = CsvNumberCheck.AreSafe(type, data.Select(r => r[i])),
                };
            }).ToList();

            return new CsvPreviewDto
            {
                Delimiter = delimiter.ToString(),
                HasHeader = query.HasHeader,
                SuggestedTableName = CsvColumnNames.SuggestTable(query.FileName),
                Columns = columns,
                Rows = data.Take(CsvImportLimits.MaxPreviewRows).Select(r => r.Select(Cut).ToArray()).ToList(),
                RowCount = data.Count,
                SampleCut = isCut,
            };
        }

        // To PreviewValueChars, without leaving half of a surrogate pair.
        internal static string Cut(string value)
        {
            if (value.Length <= CsvImportLimits.PreviewValueChars)
            {
                return value;
            }
            var length = char.IsHighSurrogate(value[CsvImportLimits.PreviewValueChars - 1])
                ? CsvImportLimits.PreviewValueChars - 1
                : CsvImportLimits.PreviewValueChars;
            return value[..length];
        }
    }
}
