using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.TableCopy.ReviewTableCopy
{
    // What a copy to another database type would do. Reads both catalogs, no rows, and writes nothing.
    // Both connections must be the session's own (the connector checks that when it opens them).
    public record ReviewTableCopyQuery(string SessionId,
        string SourceConnectionId, string SourceDatabase, string SourceSchema, string SourceTable,
        string TargetConnectionId, string TargetDatabase, string TargetSchema, string TargetTable,
        TableCopyMode Mode) : IQuery<TableCopyReviewDto>;

    public class ReviewTableCopyHandler : IQueryHandler<ReviewTableCopyQuery, TableCopyReviewDto>
    {
        private readonly IDatabaseConnector _connector;

        public ReviewTableCopyHandler(IDatabaseConnector connector)
        {
            _connector = connector;
        }

        public async Task<TableCopyReviewDto> Handle(ReviewTableCopyQuery request, CancellationToken cancellationToken)
        {
            // In the copy's order (TableCopyExecution), so that a problem with both is the same one.
            await using var target = await _connector.OpenAsync(request.SessionId, request.TargetConnectionId, request.TargetDatabase, cancellationToken);
            await using var source = await _connector.OpenAsync(request.SessionId, request.SourceConnectionId, request.SourceDatabase, cancellationToken);

            var review = await TableCopyAcrossTypes.ReviewAsync(source, target, new TableCopySpec
            {
                SourceSchema = request.SourceSchema,
                SourceTable = request.SourceTable,
                TargetSchema = request.TargetSchema,
                TargetTable = request.TargetTable,
                Mode = request.Mode
            }, cancellationToken);

            return new TableCopyReviewDto
            {
                Columns = review.Columns.Select(ToDto).ToList(),
                Remarks = ToDtos(review.Remarks),
                NotInNewTable = request.Mode == TableCopyMode.Create ? TableCopyReviewText.NotInNewTable : null,
                Blocker = review.Blocker,
                Script = TableCopyReviewText.Script(review, $"{request.SourceSchema}.{request.SourceTable}", source.ProductName, target.ProductName)
            };
        }

        private static TableCopyReviewColumnDto ToDto(TransferColumnReview column) => new()
        {
            Name = column.Name,
            SourceType = column.SourceType,
            TargetName = column.TargetName,
            TargetType = column.TargetType,
            Remarks = ToDtos(column.Remarks),
            CanStop = column.StopsIf is { } clause ? $"The copy stops if {clause}." : null
        };

        private static List<TableCopyRemarkDto> ToDtos(IEnumerable<TransferRemark> remarks)
            => remarks.Select(remark => new TableCopyRemarkDto { Weight = remark.Weight.ToString(), Text = remark.Text }).ToList();
    }
}
