using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Runtime.CompilerServices;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // The reading half of a copy between database types, for tests of a writing half: hands out a test's rows, and notices whether it
    // is read more than once, or still when the writer has returned.
    public sealed class FakeTransferSource(SharedTable table, IAsyncEnumerable<string?[]> rows) : ITableTransferSource
    {
        public FakeTransferSource(SharedTable table, params string?[][] rows) : this(table, rows.ToAsyncEnumerable()) { }

        public SharedTable Table => table;
        public IReadOnlyList<TransferRemark> RowRemarks { get; private set; } = [];
        public IReadOnlyList<SharedColumn>? Asked { get; private set; }
        public bool IsReading { get; private set; }
        public long Given { get; private set; }

        public async IAsyncEnumerable<string?[]> ReadRows(IReadOnlyList<SharedColumn> columns, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Assert.Null(Asked);
            Asked = columns;
            var places = columns.Select(column => table.Columns.ToList().IndexOf(column)).ToArray();
            IsReading = true;
            try
            {
                await foreach (var row in rows.WithCancellation(ct))
                {
                    Given++;
                    yield return [.. places.Select(place => row[place])];
                }
                RowRemarks = [new TransferRemark(TransferRemarkWeight.Fact, "Said by the rows.")];
            }
            finally
            {
                IsReading = false;
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
