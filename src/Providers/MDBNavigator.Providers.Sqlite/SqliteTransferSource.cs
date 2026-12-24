using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Runtime.CompilerServices;

namespace MDBNavigator.Providers.Sqlite
{
    // A table opened for a copy to another database type. Its thread reads, and SqliteRowPipe hands the rows over. All in one read transaction: until the last row
    // is read, other programs can't save a change to a file that isn't in WAL mode.
    internal sealed class SqliteTransferSource : ITableTransferSource
    {
        private readonly TaskCompletionSource<(SharedTable Table, List<SqliteSourceColumn> Columns)> _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<IReadOnlyList<SharedColumn>> _wanted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SqliteRowPipe _pipe = new();
        private SqliteWork _work = null!;

        private SqliteTransferSource()
        {
        }

        public SharedTable Table { get; private set; } = null!;
        public IReadOnlyList<TransferRemark> RowRemarks { get; private set; } = [];

        internal static async Task<SqliteTransferSource> OpenAsync(SqliteWorkPlaces places, SqliteFolder folder, string database, string schema, string table, TimeSpan timeout, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var source = new SqliteTransferSource();
            source._work = await SqliteFillingRun.StartAsync(places, folder, database, write: false, work => source.Serve(work, schema, table), timeout, SqliteTableCopier.NoFreePlace, ct);
            try
            {
                // When the work ends first, it is with the error.
                await await Task.WhenAny(source._opened.Task, source._work.Done).WaitAsync(ct);
                source.Table = (await source._opened.Task).Table;
                return source;
            }
            catch
            {
                await source.DisposeAsync();
                throw;
            }
        }

        // ---- On the work's thread ----

        private void Serve(SqliteWork work, string schema, string table)
        {
            work.Execute("BEGIN");
            var (info, columns) = SqliteTransferReader.Read(work, schema, table);
            var shared = SqliteTransferReader.Describe(info, columns.Select(column => column.Shared).ToList(), SqliteTableCopier.CountRows(work, info), []);
            _opened.SetResult((shared, columns));
            // Until the writing half has checked and made its table.
            SqliteRowPipe.Wait(work, _wanted.Task);
            _pipe.Fill(work, Rows(work, shared, columns, _wanted.Task.Result));
        }

        private IEnumerable<string?[]> Rows(SqliteWork work, SharedTable table, List<SqliteSourceColumn> all, IReadOnlyList<SharedColumn> wanted)
        {
            var columns = wanted.Select(one => all.First(column => column.Shared == one)).ToList();
            var number = 0L;
            foreach (var row in SqliteTableRows.Read(work, table.Name, wanted.Select(column => column.Name).ToList(), asTexts: true))
            {
                number++;
                var texts = new string?[row.Length];
                for (var i = 0; i < texts.Length; i++)
                {
                    (texts[i], var problem) = columns[i].Read(row[i]);
                    if (problem is not null)
                    {
                        // The columns after it too: one of them can be the key, which names the row.
                        for (var j = i; j < texts.Length; j++)
                        {
                            texts[j] = row[j] is { } value ? columns[j].Read(value).Text ?? SqliteSourceColumn.Shown(value) : null;
                        }
                        throw new TransferValueException(table, wanted, texts, number, i, problem);
                    }
                }
                // The numbers count too, now that they are texts.
                if (SqliteRowPipe.CharactersOf(texts) > SqliteTableRows.MaxRow)
                {
                    throw new InvalidScriptException(SqliteTableRows.TooLongAsText(number));
                }
                yield return texts;
            }
            if (work.ReadWithoutLock is { HasChanged: true })
            {
                throw new InvalidScriptException(SqliteTableCopier.SourceChanged);
            }
            RowRemarks = columns.Select(column => column.Note).OfType<TransferRemark>().ToList();
        }

        // ---- For the writing half ----

        public async IAsyncEnumerable<string?[]> ReadRows(IReadOnlyList<SharedColumn> columns, [EnumeratorCancellation] CancellationToken ct = default)
        {
            _wanted.SetResult(columns);
            // When the work ends before it fills the pipe, somebody has to end the rows.
            _ = _work.Done.ContinueWith(done => _pipe.End(done.Exception?.InnerException), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            await foreach (var row in _pipe.ReadAllAsync(ct))
            {
                yield return row;
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await _work.EndAsync();
            }
            catch (ChangesKeptException)
            {
                // SQLite is inside one long call. Nothing was written here, and the thread keeps its place until it is over.
            }
        }
    }
}
