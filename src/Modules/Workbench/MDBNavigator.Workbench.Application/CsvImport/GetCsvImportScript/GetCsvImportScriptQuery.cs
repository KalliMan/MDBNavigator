using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.CsvImport.GetCsvImportScript
{
    // The statements an import would run, with the first rows of the sample as INSERT literals. Checks the target (catalog
    // reads) and runs nothing. The file's rows are the user's data: never logged.
    public record GetCsvImportScriptQuery(string SessionId, string ConnectionId, string DatabaseName, CsvImportOptions Options,
        bool SampleIsWholeFile, Stream Sample) : IQuery<CsvImportScriptDto>, IConnectionRequest;

    public class GetCsvImportScriptHandler : ConnectionRequestHandler<GetCsvImportScriptQuery, CsvImportScriptDto>
    {
        public GetCsvImportScriptHandler(IDatabaseConnector connector) : base(connector) { }

        protected override async Task<CsvImportScriptDto> Handle(GetCsvImportScriptQuery request, IDatabaseClient database,
            CancellationToken cancellationToken)
        {
            using var text = CsvText.OpenReader(request.Sample);
            var reader = new CsvRecordReader(text, CsvDelimiters.CharOf(request.Options.Delimiter), inputIsCut: !request.SampleIsWholeFile);

            var lines = new CsvLineMap();
            var rows = new List<string?[]>();
            var moreRows = !request.SampleIsWholeFile;
            await foreach (var row in CsvImportRows.ReadAsync(reader, request.Options, lines, cancellationToken))
            {
                if (rows.Count == CsvImportLimits.MaxScriptRows)
                {
                    moreRows = true;
                    break;
                }
                rows.Add(row);
            }

            try
            {
                var script = await database.TableImport.BuildScript(request.Options.ToSpec(), rows, moreRows, cancellationToken);
                return new CsvImportScriptDto { Script = script, RowsInScript = rows.Count, MoreRows = moreRows };
            }
            catch (TableImportFailedException ex)
            {
                // A 400, as for a row that can't be read.
                throw lines.Explain(ex);
            }
        }
    }
}
