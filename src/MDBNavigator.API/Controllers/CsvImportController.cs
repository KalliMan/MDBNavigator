using MDBNavigator.API.Demo;
using MDBNavigator.API.DTOs;
using MDBNavigator.API.Filters;
using MDBNavigator.API.RateLimiting;
using MDBNavigator.API.Uploads;
using MDBNavigator.SharedKernel.Messaging;
using MDBNavigator.Workbench.Application.CsvImport;
using MDBNavigator.Workbench.Application.CsvImport.GetCsvImportScript;
using MDBNavigator.Workbench.Application.CsvImport.ImportCsv;
using MDBNavigator.Workbench.Application.CsvImport.PreviewCsv;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace MDBNavigator.API.Controllers
{
    // Import CSV (2.7). Preview and script never write, so demo guests may use them; import is refused to guests before
    // any of the file is read, because the demo's role can't write. Multipart uploads read by hand: see CsvUploadReader.
    // The file's content and name are never logged.
    [EnableRateLimiting(RateLimitPolicies.Query)]
    // Without this, MVC reads the whole multipart body before the action runs, even though no parameter takes it.
    [DisableFormValueModelBinding]
    public class CsvImportController : BaseApiController
    {
        // The start of a file: parsed, nothing else. No connection.
        [HttpPost("preview")]
        [RequestSizeLimit(CsvUploadReader.SampleRequestBytes)]
        public async Task<IActionResult> Preview([FromServices] IQueryHandler<PreviewCsvQuery, CsvPreviewDto> handler, CancellationToken cancellationToken)
        {
            var (options, file) = await CsvUploadReader.ReadAsync<CsvPreviewRequest>(Request, cancellationToken);
            return Ok(await handler.Handle(
                new PreviewCsvQuery(options.FileName, options.Delimiter, options.HasHeader, options.SampleIsWholeFile, file), cancellationToken));
        }

        // The statements an import would run. Checks the target; runs nothing.
        [HttpPost("script/{connectionId}")]
        [RequestSizeLimit(CsvUploadReader.SampleRequestBytes)]
        public async Task<IActionResult> Script(string connectionId,
            [FromServices] IQueryHandler<GetCsvImportScriptQuery, CsvImportScriptDto> handler, CancellationToken cancellationToken)
        {
            var (options, file) = await CsvUploadReader.ReadAsync<CsvImportRequest>(Request, cancellationToken);
            return Ok(await handler.Handle(new GetCsvImportScriptQuery(SessionId, connectionId, options.Database, options.ToOptions(),
                options.SampleIsWholeFile, file), cancellationToken));
        }

        // 200 also when the file or a value was refused (Imported is false): the dialog shows the line. 400 or 404 for a
        // request that can't be done as asked. [RefuseGuests] is on this action only: preview and script work for guests.
        [HttpPost("import/{connectionId}")]
        [RefuseGuests]
        [RunOnce]
        [RequestSizeLimit(CsvUploadReader.ImportRequestBytes)]
        public async Task<IActionResult> Import(string connectionId,
            [FromServices] ICommandHandler<ImportCsvCommand, CsvImportResultDto> handler, CancellationToken cancellationToken)
        {
            var (options, file) = await CsvUploadReader.ReadAsync<CsvImportRequest>(Request, cancellationToken);
            return Ok(await handler.Handle(new ImportCsvCommand(SessionId, connectionId, options.Database, options.ToOptions(), file), cancellationToken));
        }
    }
}
