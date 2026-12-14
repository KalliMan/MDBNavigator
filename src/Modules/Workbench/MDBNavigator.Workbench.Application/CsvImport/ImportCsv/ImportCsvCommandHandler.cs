using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.CsvImport.ImportCsv
{
    public class ImportCsvCommandHandler : ICommandHandler<ImportCsvCommand, CsvImportResultDto>
    {
        private readonly IDatabaseConnector _connector;

        public ImportCsvCommandHandler(IDatabaseConnector connector)
        {
            _connector = connector;
        }

        public async Task<CsvImportResultDto> Handle(ImportCsvCommand request, CancellationToken cancellationToken)
        {
            await using var database = await _connector.OpenAsync(request.SessionId, request.ConnectionId, request.DatabaseName, cancellationToken);

            // Row number -> file line, for a database error that names a data row.
            var lines = new CsvLineMap();
            using var text = CsvText.OpenReader(request.File);
            var reader = new CsvRecordReader(text, CsvDelimiters.CharOf(request.Options.Delimiter), inputIsCut: false);

            try
            {
                var rows = await database.TableImport.Import(request.Options.ToSpec(),
                    CsvImportRows.ReadAsync(reader, request.Options, lines, cancellationToken), cancellationToken);
                return new CsvImportResultDto { Imported = true, RowsImported = rows };
            }
            catch (CsvFormatException ex)
            {
                // A file that can't be read, or a row that doesn't fit, is an answer for the dialog to show, not an HTTP
                // error. Everything was rolled back.
                return new CsvImportResultDto { Imported = false, RowsImported = 0, Error = ex.Message, Line = ex.Line };
            }
            catch (TableImportFailedException ex)
            {
                // The database refused a value or the commit. It counts data rows; the file line is what the user can find
                // in their editor. The provider's message leaves out its own place when it named the row, so the user sees
                // one line number, not two that differ.
                long? line = ex.Row is { } row ? lines.LineOf(row) : null;
                var place = line is null ? null : ex.Column is null ? $"Line {line}: " : $"Line {line}, column {ex.Column}: ";
                return new CsvImportResultDto
                {
                    Imported = false,
                    RowsImported = 0,
                    Error = place + ex.Message,
                    Line = line
                };
            }
        }
    }
}
