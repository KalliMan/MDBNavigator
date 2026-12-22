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
            try
            {
                return await ImportAsync(request, cancellationToken);
            }
            finally
            {
                // Takes the rest of a file that was refused early. Five seconds after an answer Kestrel closes the connection, and
                // a browser that is still sending then shows "Network Error" in place of the reason. Stop ends this too.
                try
                {
                    await request.File.CopyToAsync(Stream.Null, cancellationToken);
                }
                catch (Exception)
                {
                    // The upload itself broke, was stopped or is too long: what was thrown or returned before says it.
                }
            }
        }

        private async Task<CsvImportResultDto> ImportAsync(ImportCsvCommand request, CancellationToken cancellationToken)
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
                // The database refused a value or the commit.
                var refused = lines.Explain(ex);
                return ex.Kept is null
                    ? new CsvImportResultDto { Imported = false, RowsImported = 0, Error = refused.MessageWithValue, Line = refused.Line }
                    // "Nothing was written" would be false. When the file itself was wrong, it knows its line.
                    : new CsvImportResultDto { Imported = false, RowsImported = 0, Error = $"{refused.MessageWithValue.TrimEnd('.')}. {ex.Kept}", Line = refused.Line ?? (ex.InnerException as CsvFormatException)?.Line, OutcomeUnknown = true };
            }
            catch (ChangesKeptException ex)
            {
                return new CsvImportResultDto { Imported = false, RowsImported = 0, Error = ex.Message, OutcomeUnknown = true };
            }
        }
    }
}
