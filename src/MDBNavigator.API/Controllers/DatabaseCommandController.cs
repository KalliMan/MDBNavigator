using MDBNavigator.API.DTOs;
using MDBNavigator.API.Filters;
using MDBNavigator.API.RateLimiting;
using MDBNavigator.SharedKernel.Messaging;
using MDBNavigator.Workbench.Application.Queries;
using MDBNavigator.Workbench.Application.Queries.CancelQuery;
using MDBNavigator.Workbench.Application.Queries.RunQuery;
using MDBNavigator.Workbench.Application.Scripts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace MDBNavigator.API.Controllers
{
    public class DatabaseCommandController : BaseApiController
    {
        // Starts a streamed execution: 202 at once, results and the outcome arrive via SignalR.
        [HttpPost]
        [RunOnce]
        [EnableRateLimiting(RateLimitPolicies.Query)]
        public async Task<IActionResult> Execute([FromBody] DatabaseSQLCommandQuery value,
            [FromServices] ICommandHandler<RunQueryCommand, CommandAcknowledgedDto> handler, CancellationToken cancellationToken)
            => Accepted(await handler.Handle(
                new RunQueryCommand(SessionId, value.ConnectionId, value.ExecutionId, value.DatabaseName, value.CmdQuery, value.Plan), cancellationToken));

        // The outcome is reported by the CommandFinished hub message (status Cancelled).
        [HttpPost("cancel/{executionId}")]
        public async Task<IActionResult> Cancel(string executionId,
            [FromServices] ICommandHandler<CancelQueryCommand> handler, CancellationToken cancellationToken)
        {
            await handler.Handle(new CancelQueryCommand(SessionId, executionId), cancellationToken);
            return NoContent();
        }

        [HttpGet("tableRecordsScript/{connectionId}")]
        public async Task<IActionResult> GetTopNTableRecordsScript(string connectionId, [FromQuery] string database, [FromQuery] string schema, [FromQuery] string table, [FromQuery] int? recordsNumber,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.TopNTableRecords, schema, table, recordsNumber), cancellationToken));

        [HttpGet("createNewTableScript/{connectionId}")]
        public async Task<IActionResult> GetCreateNewTableScript(string connectionId, [FromQuery] string database, [FromQuery] string schema,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.CreateNewTable, schema), cancellationToken));

        [HttpGet("createTableScript/{connectionId}")]
        public async Task<IActionResult> GetCreateTableScript(string connectionId, [FromQuery] string database, [FromQuery] string schema, [FromQuery] string table,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.CreateTable, schema, table), cancellationToken));

        [HttpGet("dropTableScript/{connectionId}")]
        public async Task<IActionResult> GetDropTableScript(string connectionId, [FromQuery] string database, [FromQuery] string schema, [FromQuery] string table,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.DropTable, schema, table), cancellationToken));

        // The only script that reads documents: MongoDB's, from a sample.
        [HttpGet("insertTableScript/{connectionId}")]
        [EnableRateLimiting(RateLimitPolicies.SchemaReads)]
        public async Task<IActionResult> GetInsertTableScript(string connectionId, [FromQuery] string database, [FromQuery] string schema, [FromQuery] string table,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.InsertTable, schema, table), cancellationToken));

        [HttpGet("procedureDefinition/{connectionId}")]
        public async Task<IActionResult> GetProcedureDefinition(string connectionId, [FromQuery] string database, [FromQuery] string schema, [FromQuery] string name,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.ProcedureDefinition, schema, name), cancellationToken));

        [HttpGet("createStoredProcedureScript/{connectionId}")]
        public async Task<IActionResult> GetCreateStoredProcedureScript(string connectionId, [FromQuery] string database, [FromQuery] string schema,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.CreateStoredProcedure, schema), cancellationToken));

        [HttpGet("createFunctionScript/{connectionId}")]
        public async Task<IActionResult> GetCreateFunctionScript(string connectionId, [FromQuery] string database, [FromQuery] string schema,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.CreateFunction, schema), cancellationToken));

        [HttpGet("dropProcedureScript/{connectionId}")]
        public async Task<IActionResult> GetDropProcedureScript(string connectionId, [FromQuery] string database, [FromQuery] string schema, [FromQuery] string name,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.DropProcedure, schema, name), cancellationToken));

        [HttpGet("viewDefinition/{connectionId}")]
        public async Task<IActionResult> GetViewDefinition(string connectionId, [FromQuery] string database, [FromQuery] string schema, [FromQuery] string name,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.ViewDefinition, schema, name), cancellationToken));

        [HttpGet("createViewScript/{connectionId}")]
        public async Task<IActionResult> GetCreateViewScript(string connectionId, [FromQuery] string database, [FromQuery] string schema,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.CreateView, schema), cancellationToken));

        [HttpGet("dropViewScript/{connectionId}")]
        public async Task<IActionResult> GetDropViewScript(string connectionId, [FromQuery] string database, [FromQuery] string schema, [FromQuery] string name,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.DropView, schema, name), cancellationToken));

        [HttpGet("createPackageScript/{connectionId}")]
        public async Task<IActionResult> GetCreatePackageScript(string connectionId, [FromQuery] string database, [FromQuery] string schema,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.CreatePackage, schema), cancellationToken));

        [HttpGet("packageDefinition/{connectionId}")]
        public async Task<IActionResult> GetPackageDefinition(string connectionId, [FromQuery] string database, [FromQuery] string schema, [FromQuery] string name,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.PackageDefinition, schema, name), cancellationToken));

        [HttpGet("dropPackageScript/{connectionId}")]
        public async Task<IActionResult> GetDropPackageScript(string connectionId, [FromQuery] string database, [FromQuery] string schema, [FromQuery] string name,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.DropPackage, schema, name), cancellationToken));

        [HttpGet("countDocumentsScript/{connectionId}")]
        public async Task<IActionResult> GetCountDocumentsScript(string connectionId, [FromQuery] string database, [FromQuery] string schema, [FromQuery] string table,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.CountDocuments, schema, table), cancellationToken));

        [HttpGet("renameTableScript/{connectionId}")]
        public async Task<IActionResult> GetRenameTableScript(string connectionId, [FromQuery] string database, [FromQuery] string schema, [FromQuery] string table,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.RenameTable, schema, table), cancellationToken));

        [HttpGet("createNewIndexScript/{connectionId}")]
        public async Task<IActionResult> GetCreateNewIndexScript(string connectionId, [FromQuery] string database, [FromQuery] string schema, [FromQuery] string table,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.CreateNewIndex, schema, table), cancellationToken));

        [HttpGet("indexDefinition/{connectionId}")]
        public async Task<IActionResult> GetIndexDefinition(string connectionId, [FromQuery] string database, [FromQuery] string schema, [FromQuery] string table, [FromQuery] string name,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.IndexDefinition, schema, table, Index: name), cancellationToken));

        [HttpGet("dropIndexScript/{connectionId}")]
        public async Task<IActionResult> GetDropIndexScript(string connectionId, [FromQuery] string database, [FromQuery] string schema, [FromQuery] string table, [FromQuery] string name,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.DropIndex, schema, table, Index: name), cancellationToken));

        // The three scripts about whole databases. "database" is the one that is opened, another than the script is about.
        [HttpGet("createDatabaseScript/{connectionId}")]
        public async Task<IActionResult> GetCreateDatabaseScript(string connectionId, [FromQuery] string database,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.CreateDatabase, ""), cancellationToken));

        [HttpGet("dropDatabaseScript/{connectionId}")]
        public async Task<IActionResult> GetDropDatabaseScript(string connectionId, [FromQuery] string database, [FromQuery] string name,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.DropDatabase, "", name), cancellationToken));

        [HttpGet("renameDatabaseScript/{connectionId}")]
        public async Task<IActionResult> GetRenameDatabaseScript(string connectionId, [FromQuery] string database, [FromQuery] string name,
            [FromServices] IQueryHandler<GetScriptQuery, string> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetScriptQuery(SessionId, connectionId, database, ScriptKind.RenameDatabase, "", name), cancellationToken));
    }
}
