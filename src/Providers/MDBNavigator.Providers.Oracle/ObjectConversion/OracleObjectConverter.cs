using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;
using Oracle.ManagedDataAccess.Client;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;

namespace MDBNavigator.Providers.Oracle
{
    // Oracle's side of Convert to…
    internal sealed class OracleObjectConverter : IObjectConverter
    {
        private const int CheckSeconds = 30;
        // As many mistakes as a report can use; the rest often follows from the first.
        private const int MaxMistakes = 3;
        // "Success with compilation error": what the log gets for a routine with mistakes.
        private const int HasMistakes = 24344;
        // What a DROP says when there is none.
        private const int NoSuchRoutine = 4043;
        private const int NoSuchView = 942;
        private const int UsedSeconds = 10;

        // What becomes invalid when one of these does. A table doesn't, and a package's text neither: whoever uses the package needs only its specification.
        // All of an owner at once: a query for each object took 10 seconds for 500 of them.
        private const string UsedQuery = @"
SELECT d.name, d.type, d.referenced_owner, d.referenced_name, d.referenced_type
FROM sys.all_dependencies d
WHERE d.owner = :owner_name AND d.referenced_link_name IS NULL
  AND d.referenced_type IN ('PROCEDURE', 'FUNCTION', 'PACKAGE', 'TYPE', 'VIEW', 'SYNONYM')
  AND (d.referenced_owner = 'PUBLIC' OR d.referenced_owner IN (SELECT u.username FROM sys.all_users u WHERE u.oracle_maintained = 'N'))";

        private const string IsTakenQuery = "SELECT COUNT(*) FROM sys.all_objects WHERE owner = :owner_name AND object_name = :object_name AND object_type IN (" + OracleNewTable.KindsWithSharedNames + ")";

        private const string IsInvalidQuery = "SELECT COUNT(*) FROM sys.all_objects WHERE owner = :owner_name AND object_name = :object_name AND status = 'INVALID'";

        // The kinds of object that share their names with views, procedures and functions.
        private const string OldQuery = @"
SELECT o.object_type, o.editionable,
       (SELECT COUNT(*) FROM sys.all_triggers t WHERE t.table_owner = o.owner AND t.table_name = o.object_name AND o.object_type = 'VIEW')
         + (SELECT COUNT(*) FROM sys.all_constraints c WHERE c.owner = o.owner AND c.table_name = o.object_name AND o.object_type = 'VIEW' AND c.constraint_type IN ('P', 'U', 'R')),
       (SELECT COUNT(*) FROM sys.all_tab_comments m WHERE m.owner = o.owner AND m.table_name = o.object_name AND o.object_type = 'VIEW' AND m.comments IS NOT NULL)
         + (SELECT COUNT(*) FROM sys.all_col_comments m WHERE m.owner = o.owner AND m.table_name = o.object_name AND o.object_type = 'VIEW' AND m.comments IS NOT NULL)
FROM sys.all_objects o
WHERE o.owner = :owner_name AND o.object_name = :object_name
  AND o.object_type IN (" + OracleNewTable.KindsWithSharedNames + @")
ORDER BY DECODE(o.object_type, 'MATERIALIZED VIEW', 0, 1)";

        private readonly OracleClient _client;
        private readonly OracleScriptGenerator _scripts;

        internal OracleObjectConverter(OracleClient client, OracleScriptGenerator scripts)
        {
            _client = client;
            _scripts = scripts;
        }

        public async Task<ObjectSource> ReadSource(ObjectKind kind, string schema, string name, CancellationToken ct = default)
        {
            _client.CheckSchema(schema);
            var written = OracleIdentifier.WriteInput(name, nameof(name));
            var (text, whyNot) = kind == ObjectKind.View ? await _scripts.ReadViewStatementAsync(name, ct) : await _scripts.ReadRoutineStatementAsync(name, kind.ToString().ToUpperInvariant(), ct);
            if (whyNot is not null)
            {
                return ObjectSource.NotRead(whyNot);
            }
            if (text is null)
            {
                throw new DatabaseObjectNotFoundException($"{kind} {schema}.{name} was not found.");
            }
            // The text of a wrapped one is letters that only the server can read.
            if (kind != ObjectKind.View && OracleObjectHeader.Read(text) is { } header && OracleUnit.Tokens(text[header.NameEnd..]).FirstOrDefault().Is("WRAPPED"))
            {
                return ObjectSource.NotRead($"The text of {written} is wrapped: its owner hid what it does, so there is nothing to convert.");
            }
            return ObjectSource.Of(text, "In Oracle an empty text is NULL, and || takes a NULL for an empty text.");
        }

        public async Task<ObjectTarget> ReadTarget(ObjectKind kind, string schema, string name, CancellationToken ct = default)
        {
            _client.CheckSchema(schema);
            OracleIdentifier.WriteInput(name, nameof(name));
            var (problem, whyNoCheck) = await AskAsync(kind, schema, name, ct);
            // A new view needs no check.
            var whyNotCreate = kind == ObjectKind.View ? null : whyNoCheck;
            if (problem is not null)
            {
                return new ObjectTarget(problem, null, null, new OracleNewObjectScripts(kind, schema, name, null));
            }
            var found = (await _client.Connection.QueryAsync<(string Kind, string? Editionable, int Lost, int Comments)>(
                OracleCommands.Command(OldQuery, new { owner_name = schema, object_name = name }, ct))).AsList();
            if (found.Count == 0)
            {
                return new ObjectTarget(null, whyNotCreate, null, new OracleNewObjectScripts(kind, schema, name, null));
            }

            var (type, editionable, lost, comments) = found[0];
            var old = new OracleOldObject(type, editionable == "N", null, comments > 0);
            string? whyNotReplace = null;
            if (kind == ObjectKind.View ? type != "VIEW" : type is not ("PROCEDURE" or "FUNCTION"))
            {
                whyNotReplace = $"It is {(type[0] is 'A' or 'I' or 'O' ? "an" : "a")} {type.ToLowerInvariant()}, which is not replaced with a {(kind == ObjectKind.View ? "view" : "procedure or function")}.";
            }
            else if (lost > 0)
            {
                whyNotReplace = "It has triggers or constraints, which Oracle drops when the view is replaced.";
            }
            else if (kind == ObjectKind.View)
            {
                whyNotReplace = whyNoCheck;
            }
            else
            {
                // For when the new one is of the other kind: then the old one has to be dropped first.
                var (text, _) = await _scripts.ReadRoutineStatementAsync(name, type, ct);
                old = old with { Definition = text is null ? null : OracleDefinitionScript.Build([OracleObjectHeader.Read(text) is { } header ? header.Named(text, name, editionable == "N" ? "NONEDITIONABLE " : "") : text]) };
                whyNotReplace = old.Definition is null ? "This user can't read its definition, so it couldn't be put back if the new one fails."
                    : OracleScriptSplitter.Split(old.Definition).Statements.Count == 0 ? "The app can't run its definition, so it couldn't be put back if the new one fails."
                    : null;
            }
            return new ObjectTarget(null, whyNotCreate, new ExistingObject(type.ToLowerInvariant(), whyNotReplace), new OracleNewObjectScripts(kind, schema, name, whyNotReplace is null ? old : null));
        }

        // Problem: the name is too long. WhyNoCheck: CheckStatement could not remove what it makes.
        private async Task<(string? Problem, string? WhyNoCheck)> AskAsync(ObjectKind kind, string schema, string name, CancellationToken ct)
        {
            var transaction = new OracleGuardedTransaction(_client.Connection, _client.Connections, _client.Session);
            try
            {
                await OracleNewTable.CheckLengthAsync(transaction, [name], ct);
                var (what, right) = kind == ObjectKind.View ? ("view", "DROP ANY VIEW") : ("routine", "DROP ANY PROCEDURE");
                var rights = await OracleNewTable.RightsAsync(_client, transaction, ct);
                return (null, rights.Contains("own") || rights.Contains(right) ? null
                    : $"To look for mistakes the app first makes the {what} under another name and removes that one. In {schema} this needs the right {right}, which this user doesn't have.");
            }
            catch (InvalidScriptException ex)
            {
                return (ex.Message, null);
            }
            catch (TimeoutException ex)
            {
                throw new InvalidScriptException("The server didn't answer in time.", ex);
            }
            finally
            {
                await EndAsync(transaction);
            }
        }

        // Oracle creates a procedure or function with mistakes too, in place of the one that worked, and only notes them. So it is compiled once under a name that
        // nobody has, and removed again. That runs none of its code (a view with a SQL macro, whose code would run, never gets
        // here: OracleNewObjectScripts). A view with a mistake is refused, and the old one stays; but in the old one's
        // place it can be part of a circle too (SelfUseAsync), so it is made for the check when there is an old one.
        public async Task CheckStatement(NewObject created, CancellationToken ct = default)
        {
            var isView = created.Kind == ObjectKind.View;
            var header = OracleObjectHeader.Read(created.Statement) ?? throw NewObject.NotOneCreate(created.Kind);
            var name = $"MDBNAV_CHECK_{Convert.ToHexString(RandomNumberGenerator.GetBytes(8))}";
            var statement = new OracleStatement(header.Named(created.Statement, name, header.IsNonEditionable ? "NONEDITIONABLE " : ""), 1, 0, OracleStatementKind.Other);
            var transaction = new OracleGuardedTransaction(_client.Connection, _client.Connections, _client.Session);
            string Said(string text) => text.Replace(name, OracleIdentifier.Write(header.Name));
            var kind = created.Kind.ToString().ToUpperInvariant();
            List<string> mistakes = [];
            var isMade = false;
            Exception? failed = null;
            var left = OracleNewTable.Dropped.Yes;
            try
            {
                var isTaken = await transaction.QueryAsync(transaction.Command(IsTakenQuery, [OracleCopyCatalog.Name("owner_name", _client.OpenSchema), OracleCopyCatalog.Name("object_name", header.Name)]),
                    (_, reader) => reader.Read() && reader.GetInt32(0) > 0, UsedSeconds, ct);
                isMade = !isView || isTaken;
                if (isMade)
                {
                    await transaction.DefineAsync(statement.Text, CheckSeconds, ct);
                    mistakes = (await Task.Run(() => OracleCompileErrors.Read(_client.Connection, statement, statement.Text, _client.Session.Charset), CancellationToken.None))
                        .Where(mistake => mistake.Severity == OracleCompileErrors.Error).Select(mistake => Said(mistake.Text)).ToList();
                    // Not for a view, which the server refuses by itself. And no valid row is asked for: another user's object may not be visible (XE).
                    if (!isView && mistakes.Count == 0 && await transaction.QueryAsync(transaction.Command(IsInvalidQuery, [OracleCopyCatalog.Name("owner_name", _client.OpenSchema), OracleCopyCatalog.Name("object_name", name)]),
                        (_, reader) => reader.Read() && reader.GetInt32(0) > 0, UsedSeconds, ct))
                    {
                        mistakes.Add("It is invalid after it was compiled, and Oracle names no mistake.");
                    }
                }
                if (isTaken && mistakes.Count == 0 && await SelfUseAsync(transaction, new Used(_client.OpenSchema, name, kind), header.Name, ct) is { } circle)
                {
                    mistakes.Add(circle);
                }
            }
            catch (Exception ex)
            {
                failed = ex;
            }
            finally
            {
                left = !isMade ? left : await DropAsync(transaction, $"DROP {kind} {OracleIdentifier.Write(_client.OpenSchema)}.{name}", isView ? NoSuchView : NoSuchRoutine);
                await EndAsync(transaction);
            }

            // After a Stop nobody reads what is left. It is removed when the server lets it go.
            if (failed is OperationCanceledException)
            {
                ExceptionDispatchInfo.Throw(failed);
            }
            var rest = left switch
            {
                OracleNewTable.Dropped.Later => $" To look for mistakes the app makes it as {name}. That one is removed when the server has ended; if it is there later, you can drop it.",
                OracleNewTable.Dropped.Unknown => $" To look for mistakes the app made it as {name}, and couldn't remove that one. If it is there, you can drop it.",
                _ => ""
            };
            switch (failed)
            {
                case null when mistakes.Count > 0 || rest.Length > 0:
                    var more = mistakes.Count > MaxMistakes ? $" And {mistakes.Count - MaxMistakes} more." : "";
                    throw new OracleStatementException((mistakes.Count == 0 ? "It wasn't created." : "Oracle finds mistakes in it: " + string.Join(" ", mistakes.Take(MaxMistakes)) + more) + rest, HasMistakes);
                case null:
                    return;
                case TimeoutException:
                    throw new OracleDatabaseException("The server didn't check it in time. You can open it as a script." + rest, OracleErrors.Cancelled);
                // The server made nothing.
                case OracleStatementException refused:
                    throw new OracleStatementException(Said(refused.Message) + rest, refused.Number);
                case DbException:
                    throw new OracleDatabaseException(Said(failed.Message) + rest, failed.Data[OracleDatabaseException.NumberKey] as int? ?? 0);
                default:
                    ExceptionDispatchInfo.Throw(failed);
                    return;
            }
        }

        // Why the new object wouldn't work although its copy for the check is fine: in what the copy uses, the old object is still there. Null: it would. What this user may not see isn't found.
        private async Task<string?> SelfUseAsync(OracleGuardedTransaction transaction, Used copy, string name, CancellationToken ct)
        {
            var clock = Stopwatch.StartNew();
            var ofOwners = new Dictionary<string, ILookup<Used, Used>>(StringComparer.Ordinal);
            async Task<IEnumerable<Used>> UsesOf(Used one)
            {
                if (!ofOwners.TryGetValue(one.Owner, out var uses))
                {
                    var left = UsedSeconds - (int)clock.Elapsed.TotalSeconds;
                    ofOwners[one.Owner] = uses = left > 0 ? await UsesOfAsync(transaction, one.Owner, left, ct) : throw new TimeoutException();
                }
                return uses[one];
            }
            bool IsOld(Used one) => one.Owner == _client.OpenSchema && one.Name == name;

            var written = OracleIdentifier.Write(name);
            var direct = (await UsesOf(copy)).ToList();
            if (direct.Exists(IsOld))
            {
                return copy.Type == "VIEW" ? $"It reads {written}, which it would replace."
                    : $"It uses {written}, which is there already, where it may mean itself, such as in a call without brackets. You can open it as a script.";
            }
            // Two objects that need each other can't work outside of a package: each is compiled only when the other one is (tried). Oracle makes the second one all the
            // same, and then both are broken. First: what the new one itself uses, through which the rest was found.
            var seen = direct.ToHashSet();
            var waiting = new Queue<(Used Object, string First)>(direct.Select(one => (one, OracleIdentifier.Write(one.Name))));
            while (waiting.TryDequeue(out var next))
            {
                foreach (var one in await UsesOf(next.Object))
                {
                    if (IsOld(one))
                    {
                        return $"It uses {next.First}, which needs {written} itself. In Oracle two objects can't need each other outside of a package, so neither would work.";
                    }
                    if (seen.Add(one))
                    {
                        waiting.Enqueue((one, next.First));
                    }
                }
            }
            return null;
        }

        private sealed record Used(string Owner, string Name, string Type);

        private static Task<ILookup<Used, Used>> UsesOfAsync(OracleGuardedTransaction transaction, string owner, int limitSeconds, CancellationToken ct)
            => transaction.QueryAsync(transaction.Command(UsedQuery, [OracleCopyCatalog.Name("owner_name", owner)]), (_, reader) =>
            {
                var found = new List<(Used By, Used Object)>();
                while (reader.Read())
                {
                    found.Add((new Used(owner, reader.GetString(0), reader.GetString(1)), new Used(reader.GetString(2), reader.GetString(3), reader.GetString(4))));
                }
                return found.ToLookup(pair => pair.By, pair => pair.Object);
            }, limitSeconds, ct);

        private async Task<OracleNewTable.Dropped> DropAsync(OracleGuardedTransaction transaction, string sql, int missing)
        {
            if (transaction.StillBusy is { } busy)
            {
                // The connection that was given up is still making it.
                _client.DisposeAfter(OracleNewTable.DropLaterAsync(_client, busy, sql, missing));
                return OracleNewTable.Dropped.Later;
            }
            // Twice, because a Cancel that came too late for its statement can hit the first one (as in OracleNewTable).
            for (var attempt = 0; attempt < 2 && transaction.StillBusy is null && _client.Connection.State == ConnectionState.Open; attempt++)
            {
                try
                {
                    await transaction.DefineAsync(sql, CheckSeconds, CancellationToken.None);
                    return OracleNewTable.Dropped.Yes;
                }
                catch (OracleStatementException ex) when (ex.Number == missing)
                {
                    return OracleNewTable.Dropped.WasGone;
                }
                catch (Exception)
                {
                    // Once more, and then on a connection of its own.
                }
            }
            return await OracleNewTable.DropElsewhereAsync(_client, sql, missing);
        }

        private async Task EndAsync(OracleGuardedTransaction transaction)
        {
            await transaction.EndAsync();
            if (transaction.StillBusy is { } busy)
            {
                _client.DisposeAfter(busy);
            }
        }
    }
}
