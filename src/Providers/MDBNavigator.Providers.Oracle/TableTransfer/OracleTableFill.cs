using MDBNavigator.Providers.Abstractions;
using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;
using System.Globalization;

namespace MDBNavigator.Providers.Oracle
{
    // The target's side of a table copy (OracleTableCopier) and of an import (OracleTableImporter): the new table or the transaction, the writer, and the end, with
    // what is left when it goes wrong.
    // - A new table is filled under a temporary name and renamed at the end (OracleNewTable). An existing one gets all rows in one transaction. Nothing here
    //   drops, empties or changes a table that exists, except for the next number of its identity column.
    // The order: CheckNewAsync, MakeAsync, OpenWriter, SaveAsync; or OpenExistingAsync, OpenWriter, SaveAsync. After any error UndoAsync.
    internal sealed class OracleTableFill
    {
        // For a lock of the whole table that another session has. Short, because an answer helps more than a wait.
        internal const int LockSeconds = 10;
        private const int Busy = 54;
        private const int BusyAfterWait = 30006;
        private const int NoPrivilege = 1031;
        // Since 23, for a table that can be written and not read.
        private const int NoSelectPrivilege = 41900;

        // A commit takes no longer for many rows, but it checks the constraints that were put off, and refreshes materialized views.
        private static readonly TimeSpan CommitWait = TimeSpan.FromMinutes(5);

        private const int IdentitySeconds = 30;
        private const int IdentityAttempts = 5;

        private readonly OracleClient _client;
        private readonly string _table;
        // "copy" or "import", for the messages.
        private readonly string _work;
        private readonly CancellationToken _ct;
        // Set before its CREATE TABLE is sent.
        private OracleNewTable? _newTable;
        private OracleCopyTable? _existing;
        private OracleRowWriter? _writer;

        internal OracleTableFill(OracleClient client, string table, string work, CancellationToken ct)
        {
            _client = client;
            _table = table;
            _work = work;
            _ct = ct;
            Transaction = new OracleGuardedTransaction(client.Connection, client.Connections, client.Session);
        }

        internal OracleGuardedTransaction Transaction { get; }

        internal bool HasWriter => _writer is not null;

        // A server's message about the table that is being filled, with the name that the user gave it.
        internal string Named(string message) => _newTable is { } table ? message.Replace(table.TemporaryName, _table) : message;

        // ---- A new table ----

        internal async Task<OracleNewTable> CheckNewAsync(IEnumerable<string> columns, bool hasKey, bool hasIdentity)
        {
            var table = new OracleNewTable(_client, Transaction, _table, _work);
            await table.CheckAsync(columns, hasKey, hasIdentity, _ct);
            return table;
        }

        // createTable: for its temporary name. From here on UndoAsync drops it.
        internal Task MakeAsync(OracleNewTable table, Func<string, string> createTable)
        {
            _newTable = table;
            return table.CreateAsync(createTable(table.TemporaryName), _ct);
        }

        // ---- An existing table ----

        // Begins the transaction: the lock that every insert takes by itself, which keeps the table's definition as it is until the end.
        internal async Task<OracleCopyTable> OpenExistingAsync()
        {
            OracleIdentifier.WriteInput(_table, "table");
            // First its kind: a view can be locked too.
            var table = await OracleCopyCatalog.ReadTargetAsync(Transaction, _client.Session, _client.OpenSchema, _table, _ct);
            if (table.WriteProblem is null)
            {
                await LockAsync(Transaction, table.WithSchema, _table, _ct);
                table = await OracleCopyCatalog.ReadTargetAsync(Transaction, _client.Session, _client.OpenSchema, _table, _ct);
            }
            return _existing = table;
        }

        internal static async Task LockAsync(OracleGuardedTransaction transaction, string withSchema, string name, CancellationToken ct)
        {
            try
            {
                await transaction.ChangeAsync(string.Create(CultureInfo.InvariantCulture, $"LOCK TABLE {withSchema} IN ROW EXCLUSIVE MODE WAIT {LockSeconds}"), [], OracleCommands.TimeoutSeconds, ct);
            }
            catch (OracleStatementException ex) when (ex.Number is Busy or BusyAfterWait)
            {
                throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                    $"Another session has locked {name}, and didn't let go within {LockSeconds} seconds. Nothing was written; try again when it is done."), ex);
            }
        }

        // ---- The rows ----

        internal OracleRowWriter OpenWriter(IReadOnlyList<OracleWrite> writes)
            => _writer = new OracleRowWriter(_client, Transaction, $"{OracleIdentifier.Write(_client.OpenSchema)}.{(_newTable is { } table ? table.TemporaryName : OracleIdentifier.Write(_table))}", writes);

        // ---- The end ----

        // Everything is written: the new table gets its name, or the transaction is saved. Until here Stop works. furthest: the highest number that was written into
        // the identity column, null for none; for an existing table only whether there is one counts, because it is looked at itself. Returns what the user must
        // know, or null.
        internal async Task<string?> SaveAsync(OracleIdentity? identity, OracleDecimal? furthest)
        {
            _ct.ThrowIfCancellationRequested();
            if (_newTable is { } table)
            {
                await Transaction.CommitAsync(CommitWait);
                if (identity is not null)
                {
                    await table.SetIdentityAsync(identity, furthest, _ct);
                }
                _ct.ThrowIfCancellationRequested();
                if (!await table.PublishAsync())
                {
                    throw new InvalidScriptException($"Something named {_table} was made in {_client.OpenSchema} during the {_work}. Choose another name.");
                }
                _newTable = null;
                if (identity is null || furthest is not { } last || OracleTableCopySql.Next(identity, last) is not null)
                {
                    return null;
                }
                // The new column has no SCALE, so its numbers end before the source's do.
                return identity.IsScaled
                    ? $"The numbers of {identity.Written} have one of the server's own in front in the source (SCALE). The new table doesn't put any in front, and counts from where the source's column began."
                    : $"The numbers of {identity.Written} have come to their end in the source. The new table begins with them again, so give the column other numbers before you add rows.";
            }
            try
            {
                await Transaction.CommitAsync(CommitWait);
            }
            catch (OracleGuardedTransaction.NotConfirmedException ex)
            {
                throw new ChangesKeptException($"The target server didn't confirm that it saved the {_work}, so it isn't known whether it did. Look at {_table} in {_client.OpenSchema}: "
                    + string.Create(CultureInfo.InvariantCulture, $"either all {_writer?.Written ?? 0} rows were added, or none."), ex);
            }
            return identity is not null && furthest is not null ? await MoveIdentityAsync(identity) : null;
        }

        // The rows are saved, so nothing that happens here makes the work fail.
        private async Task<string?> MoveIdentityAsync(OracleIdentity identity)
        {
            var table = _existing!.WithSchema;
            var reason = "";
            // Where the numbers go on when the furthest row has a fraction: Oracle, which otherwise looks for that row itself, takes no fraction (ORA-04001).
            OracleDecimal? afterFraction = null;
            for (var attempt = 1; attempt <= IdentityAttempts; attempt++)
            {
                try
                {
                    var (isRead, furthest) = await ReadFurthestAsync(identity);
                    if (IsUsedUp(identity, furthest))
                    {
                        return UsedUp(identity);
                    }
                    afterFraction = AfterFraction(identity, furthest);
                    // Without the rows nothing says that the sequence's number is beyond them.
                    var next = isRead ? await UnusedAsync(identity, furthest) ?? afterFraction : null;
                    await Transaction.DefineAsync(OracleTableCopySql.IdentityBehind(table, identity, next), IdentitySeconds, CancellationToken.None);
                    // Someone else used so many numbers in the meantime. Oracle's own look at the table can't be overtaken: it has the table for itself then.
                    if (next is { } begin && await FurthestAsync(identity) is { } later && (identity.CountsDown ? later <= begin : later >= begin))
                    {
                        if (IsUsedUp(identity, later))
                        {
                            return UsedUp(identity);
                        }
                        afterFraction = AfterFraction(identity, later);
                        await Transaction.DefineAsync(OracleTableCopySql.IdentityBehind(table, identity, afterFraction), IdentitySeconds, CancellationToken.None);
                    }
                    return null;
                }
                // It needs the table for itself for a moment.
                catch (OracleStatementException ex) when (ex.Number == Busy && attempt < IdentityAttempts)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), CancellationToken.None);
                }
                catch (Exception ex)
                {
                    reason = ex is OracleStatementException { Message: var message } ? $" ({message.Split('\n')[0]})" : "";
                    break;
                }
            }
            return $"The next number of {identity.Written} may not be behind the new rows yet: the server refused to move it{reason}. If a later row gets a number that is taken, run: {OracleTableCopySql.IdentityBehind(table, identity, afterFraction)}";
        }

        // No number is left after the furthest row, so there is nothing to move to.
        private static bool IsUsedUp(OracleIdentity identity, OracleDecimal? furthest) => furthest is { } last && NextWhole(identity, last) is null;

        // Where START WITH LIMIT VALUE goes on in a table that exists: with the next whole number after the furthest row, whatever the step is (tried).
        // Null when that is past the column's last number.
        private static OracleDecimal? NextWhole(OracleIdentity identity, OracleDecimal furthest)
        {
            var next = identity.CountsDown ? OracleDecimal.Ceiling(furthest) - 1 : OracleDecimal.Floor(furthest) + 1;
            return identity.IsPastEnd(next) ? null : next;
        }

        private static string UsedUp(OracleIdentity identity)
            => $"The next number of {identity.Written} wasn't moved: a row has the last number that the column can give, or one beyond it. A later row can get a number that is taken, so give the column other numbers before you add rows.";

        private static OracleDecimal? AfterFraction(OracleIdentity identity, OracleDecimal? furthest)
            => furthest is { } last && last != OracleDecimal.Floor(last) ? NextWhole(identity, last) : null;

        // A number that the sequence hasn't given out yet, when it is beyond every row; null when the rows are further, or nobody tells, or it is past the
        // column's last number (what the server keeps ahead can reach beyond it, and then the catalog doesn't tell the next one). So the numbers don't go back,
        // also when the highest rows were deleted. Where this gives null, and where the user can't read the rows, LIMIT VALUE counts from the rows that are
        // there, and numbers of deleted ones can be given again. It is where the sequence's next block begins, and what is left of the one before is skipped: how large that is can't
        // be known, because since 19.10 the server takes larger blocks than CACHE_SIZE when it is in a hurry (tried). Only the owner and administrators see it.
        private async Task<OracleDecimal?> UnusedAsync(OracleIdentity identity, OracleDecimal? furthest)
        {
            var next = await OracleCopyCatalog.ListAsync(Transaction, """
                SELECT s.last_number
                FROM sys.all_tab_identity_cols i JOIN sys.all_sequences s ON s.sequence_owner = i.owner AND s.sequence_name = i.sequence_name
                WHERE i.owner = :owner_name AND i.table_name = :object_name
                """, _existing!.Schema, _existing.Name, reader => reader.GetOracleDecimal(0), CancellationToken.None);
            return next is [var number] && !identity.IsPastEnd(number) && (furthest is not { } last || (identity.CountsDown ? number < last : number > last)) ? number : null;
        }

        // Who may only add rows can't read the table. Then the server's answer to the ALTER TABLE is the one that says what is missing.
        private async Task<(bool IsRead, OracleDecimal? Furthest)> ReadFurthestAsync(OracleIdentity identity)
        {
            try
            {
                return (true, await FurthestAsync(identity));
            }
            catch (OracleStatementException ex) when (ex.Number is NoPrivilege or NoSelectPrivilege)
            {
                return (false, null);
            }
        }

        private Task<OracleDecimal?> FurthestAsync(OracleIdentity identity)
            => Transaction.QueryAsync(Transaction.Command($"SELECT {(identity.CountsDown ? "MIN" : "MAX")}({identity.Written}) FROM {_existing!.WithSchema}", []),
                (_, reader) => reader.Read() && !reader.IsDBNull(0) ? reader.GetOracleDecimal(0) : (OracleDecimal?)null, IdentitySeconds, CancellationToken.None);

        // After any error, before anything else is sent. Returns what the user must be told when something stayed, or null.
        internal async Task<string?> UndoAsync()
        {
            string? kept = null;
            if (_newTable is { } table)
            {
                kept = await table.DropAsync() switch
                {
                    OracleNewTable.Dropped.Later => table.RemovedLater,
                    OracleNewTable.Dropped.Unknown => table.NotRemoved,
                    // It was there, so someone else took it away, with the rows in it.
                    OracleNewTable.Dropped.WasGone when table.IsMade => table.TakenAway,
                    _ => null
                };
            }
            else if (_writer is { HasSent: true } && Transaction.MayBeSaved)
            {
                kept = $"The connection was closed in the middle of the {_work}, so it isn't known whether some of the rows were saved. Look at {_table} in {_client.OpenSchema}.";
            }
            else if (_writer is { HasSent: true } && _existing?.Triggers.Where(trigger => trigger.CommitsItself > 0).Select(trigger => OracleIdentifier.Write(trigger.Name)).ToList() is { Count: > 0 } triggers)
            {
                kept = $"No rows were added to {_table}, but it has a trigger that saves in a transaction of its own ({string.Join(", ", triggers)}), and what that wrote stays.";
            }
            await EndAsync();
            return kept;
        }

        // Also after a success: nothing is open then, but a Stop can have come too late.
        internal async Task EndAsync()
        {
            await Transaction.EndAsync();
            if (Transaction.StillBusy is { } busy)
            {
                _client.DisposeAfter(busy);
            }
        }
    }
}
