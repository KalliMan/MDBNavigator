using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.SharedKernel.Messaging;
using System.Diagnostics;

namespace MDBNavigator.Workbench.Application.TableCopy.ReviewTableCopyBatch
{
    // What a copy of several tables to another database type would do. Reads both catalogs, no rows, and writes nothing.
    // Answers with the first tables only when the time is over; the caller asks again for the rest.
    public record ReviewTableCopyBatchQuery(string SessionId, string SourceConnectionId, string SourceDatabase, string SourceSchema,
        string TargetConnectionId, string TargetDatabase, string TargetSchema, IReadOnlyList<string> Tables, BatchCopyMode Mode = BatchCopyMode.Create)
        : IQuery<TableCopyBatchReviewDto>;

    public class ReviewTableCopyBatchHandler : IQueryHandler<ReviewTableCopyBatchQuery, TableCopyBatchReviewDto>
    {
        private readonly IDatabaseConnector _connector;
        private readonly IDatabaseErrorDescriber? _errorDescriber;

        public ReviewTableCopyBatchHandler(IDatabaseConnector connector, IDatabaseErrorDescriber? errorDescriber = null)
        {
            _connector = connector;
            _errorDescriber = errorDescriber;
        }

        public async Task<TableCopyBatchReviewDto> Handle(ReviewTableCopyBatchQuery request, CancellationToken cancellationToken)
        {
            var stopwatch = Stopwatch.StartNew();
            var reviews = new List<TableCopyBatchTableReviewDto>();
            foreach (var table in request.Tables)
            {
                // Never before the first one, or a caller that asks for the rest would ask for ever.
                if (reviews.Count > 0 && stopwatch.ElapsedMilliseconds >= TableCopyLimits.ReviewBatchMs)
                {
                    break;
                }
                reviews.Add(await ReviewAsync(request, table, cancellationToken));
            }

            return new TableCopyBatchReviewDto { Tables = reviews };
        }

        private async Task<TableCopyBatchTableReviewDto> ReviewAsync(ReviewTableCopyBatchQuery request, string table, CancellationToken cancellationToken)
        {
            // Opened again for every table, so that an error can't leave a broken connection to the next one; the pools make it cheap.
            // In the copy's order (TableCopyRunner). An error here is every table's, so it is the request's.
            await using var target = await _connector.OpenAsync(request.SessionId, request.TargetConnectionId, request.TargetDatabase, cancellationToken);
            await using var source = await _connector.OpenAsync(request.SessionId, request.SourceConnectionId, request.SourceDatabase, cancellationToken);

            // Replacing the rows is, for each table's copy, adding them to the emptied table.
            var mode = request.Mode == BatchCopyMode.Create ? TableCopyMode.Create : TableCopyMode.Append;
            try
            {
                var review = await TableCopyAcrossTypes.ReviewAsync(source, target, new TableCopySpec
                {
                    SourceSchema = request.SourceSchema,
                    SourceTable = table,
                    TargetSchema = request.TargetSchema,
                    TargetTable = table,
                    Mode = mode
                }, cancellationToken);

                return new TableCopyBatchTableReviewDto
                {
                    Table = table,
                    Review = TableCopyReviewDto.Of(review, mode, $"{request.SourceSchema}.{table}", source.ProductName, target.ProductName)
                };
            }
            catch (Exception ex) when (TableCopyRunner.IsExpected(ex) && !cancellationToken.IsCancellationRequested)
            {
                // This table's alone: the others can still be copied.
                return new TableCopyBatchTableReviewDto { Table = table, Error = _errorDescriber?.Describe(ex) ?? ex.Message };
            }
        }
    }
}
