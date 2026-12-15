using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.TableData.GetTableRows
{
    // A table's first rows (at most TableDataLimits.MaxRows) for editing, in key order, optionally filtered by a WHERE
    // condition. The filter is the user's own SQL: it must not be logged.
    public record GetTableRowsQuery(string SessionId, string ConnectionId, string DatabaseName, string Schema, string Table, string? Filter)
        : IQuery<TableDataDto>, IConnectionRequest;

    public class GetTableRowsHandler : ConnectionRequestHandler<GetTableRowsQuery, TableDataDto>
    {
        public GetTableRowsHandler(IDatabaseConnector connector) : base(connector) { }

        protected override async Task<TableDataDto> Handle(GetTableRowsQuery request, IDatabaseClient database, CancellationToken cancellationToken)
        {
            var rows = await database.TableData.GetRows(request.Schema, request.Table, request.Filter,
                TableDataLimits.MaxRows, TableDataLimits.MaxValueChars, cancellationToken);
            return new TableDataDto
            {
                ConnectionId = request.ConnectionId,
                DataSource = database.DataSource,
                DatabaseName = request.DatabaseName,
                Schema = request.Schema,
                Table = request.Table,
                Columns = rows.Columns.Select(c => new TableDataColumnDto
                {
                    Name = c.Name,
                    DataTypeName = c.DataTypeName,
                    Category = c.Category.ToString(),
                    IsNullable = c.IsNullable,
                    KeyPosition = c.KeyPosition,
                    HasDefault = c.HasDefault,
                    ReadOnly = c.ReadOnly?.ToString()
                }).ToList(),
                HasPrimaryKey = rows.HasPrimaryKey,
                ReadOnlyReason = rows.ReadOnlyReason,
                Rows = rows.Rows,
                HasMore = rows.HasMore
            };
        }
    }
}
