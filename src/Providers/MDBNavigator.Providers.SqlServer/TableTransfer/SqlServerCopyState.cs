using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.SqlServer
{
    // Where a copy is, so that a Stop knows whether the user can have the answer before the copy has ended. For both copies into
    // SQL Server: from another SQL Server database (SqlServerTableCopier) and from another database type (SqlServerTransferWriter).
    internal sealed class SqlServerCopyState
    {
        // How long a stopped or failed copy may take to end and roll back before the user gets the answer. SqlBulkCopy
        // doesn't stop inside a long value or while the target waits for a lock, and nothing stops a rollback. The rest then
        // goes on without the user: what is left can only roll back.
        internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

        private const int Copying = 0;
        private const int Saving = 1;
        private const int GivenUp = 2;

        private int _state = Copying;
        private volatile bool _hasTriggers;

        // Triggers that may run during the copy: the target table's, or for a new table the target database's.
        internal bool HasTriggers
        {
            get => _hasTriggers;
            set => _hasTriggers = value;
        }

        // Right before the commit. False: the user was told that the copy is stopped, so it must not be saved.
        internal bool TrySave() => Interlocked.CompareExchange(ref _state, Saving, Copying) == Copying;

        // Whether the copy can be left alone, because all it can still do is roll back. Not while it is being saved, and not
        // when a trigger could save it: then only its end says what became of it.
        private bool TryGiveUp() => !HasTriggers && TryLeave();

        // The same, also with triggers, for a user who has waited long enough for them (SqlServerTableCopier.TriggerPatience).
        private bool TryLeave() => Interlocked.CompareExchange(ref _state, GivenUp, Copying) == Copying;

        // The copy's result, or the answer to a Stop. clients: those whose connections the copy uses; they stay with it until it
        // ends. sourceEnds: completes when the copy no longer reads from a source that isn't among the clients and that the
        // caller disposes; before that the copy isn't left alone.
        internal async Task<T> WaitAsync<T>(Task<T> work, IReadOnlyList<SqlServerClient> clients, CancellationToken ct, Task? sourceEnds = null)
        {
            if (await Task.WhenAny(work, PatienceEndsAsync(sourceEnds ?? Task.CompletedTask, ct)) != work)
            {
                if (TryGiveUp())
                {
                    // Stopped, and the copy doesn't react.
                    Leave(work, clients);
                    throw new OperationCanceledException(ct);
                }
                // A trigger could have saved the rows: the end of the copy says, so it is waited for, but not for ever. Not when
                // the copy is being saved (TryLeave is false then): that has no reason to take long.
                if (await Task.WhenAny(work, Task.Delay(SqlServerTableCopier.TriggerPatience)) != work && TryLeave() && !work.IsCompleted)
                {
                    // Left to end by itself, with its connections: they are disposed only after it has rolled back (and cleared
                    // the target's pool), so none goes back to the pool with the transaction open.
                    Leave(work, clients);
                    throw new ChangesKeptException("The copy was stopped, but SQL Server hasn't ended it yet, so it isn't known whether a trigger saved the rows. Check the table before you copy again.",
                        new OperationCanceledException(ct));
                }
            }
            return await work;
        }

        private static void Leave(Task work, IReadOnlyList<SqlServerClient> clients)
        {
            foreach (var client in clients)
            {
                client.DisposeAfter(work);
            }
        }

        // Ends some time after Stop; never without one.
        private static async Task PatienceEndsAsync(Task sourceEnds, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => { }, TaskScheduler.Default);
            await sourceEnds;
            await Task.Delay(Patience, CancellationToken.None);
        }
    }
}
