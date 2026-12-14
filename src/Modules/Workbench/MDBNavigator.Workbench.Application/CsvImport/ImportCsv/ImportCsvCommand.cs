using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.CsvImport.ImportCsv
{
    // Writes the whole file into a table in one transaction, reading the stream as the rows are written. The file's rows
    // are the user's data: never logged.
    public record ImportCsvCommand(string SessionId, string ConnectionId, string DatabaseName, CsvImportOptions Options, Stream File)
        : ICommand<CsvImportResultDto>;
}
