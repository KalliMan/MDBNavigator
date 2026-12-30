using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;
using MySqlConnector;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    internal sealed class MySqlObjectConverter : IObjectConverter
    {
        private const int MaxNameLength = 64;

        private readonly MySqlConnection _connection;
        private readonly MySqlServerInfo _server;
        private readonly MySqlScriptGenerator _scripts;

        public MySqlObjectConverter(MySqlConnection connection, MySqlServerInfo server)
        {
            _connection = connection;
            _server = server;
            _scripts = new MySqlScriptGenerator(connection, server);
        }

        public async Task<ObjectSource> ReadSource(ObjectKind kind, string schema, string name, CancellationToken ct = default)
        {
            // The asked kind only: a procedure and a function can share a name.
            var definition = await _scripts.ReadDefinition(MySqlKind(kind), schema, name, ct)
                ?? throw new DatabaseObjectNotFoundException($"{kind} {schema}.{name} was not found.");
            if (definition.Text is not { } text)
            {
                return ObjectSource.NotRead(MySqlDefinitionScript.WhyNotShown(definition, _server.IsMariaDb));
            }
            var clean = MySqlDefiner.Remove(text.Trim(' ', '\t', '\n', '\v', '\f', '\r'));
            if (clean is null)
            {
                return ObjectSource.NotRead($"The DEFINER of {Quote(name)} can't be read, so nothing was sent.");
            }
            var mode = definition.SqlMode is { } sqlMode ? MySqlDefinitionScript.ModeText(sqlMode) : "";
            return mode.Length > 0 ? ObjectSource.Of(clean, $"It was made with the sql_mode {mode}.") : ObjectSource.Of(clean);
        }

        public async Task<ObjectTarget> ReadTarget(ObjectKind kind, string schema, string name, CancellationToken ct = default)
        {
            var problem = name.Length > MaxNameLength ? $"The name is too long: {_server.Name} takes at most {MaxNameLength} characters." : null;
            var session = await _scripts.ReadSession(ct);
            var rules = MySqlScriptRules.From(session.SqlMode, _server.IsMariaDb);
            ExistingObject? existing = null;
            MySqlObjectKind? existingKind = null;
            string? oldDefinition = null;
            // A longer name can't be asked for: the server answers with an error.
            if (problem is null)
            {
                if (kind == ObjectKind.View)
                {
                    (existing, existingKind) = await ReadViewName(schema, name, ct);
                }
                else
                {
                    (existing, existingKind, oldDefinition) = await ReadRoutineName(schema, name, session, rules, ct);
                }
            }

            return new ObjectTarget(problem, null, existing,
                new MySqlNewObjectScripts(kind, QuoteInput(name, nameof(name)), rules, existingKind, oldDefinition));
        }

        // PREPARE takes one statement only, and the server's own parser decides where that ends. Without this, "CREATE PROCEDURE p() BEGIN …;
        // END; DROP TABLE t" would drop the table: the driver sends several statements in one command. The text goes in as a parameter.
        public async Task CheckStatement(NewObject created, CancellationToken ct = default)
        {
            try
            {
                await _connection.ExecuteAsync(MySqlCommands.Command("PREPARE mdbnav_check FROM @Text", new { Text = created.Statement }, ct));
            }
            // MySQL can't prepare the CREATE of a routine. It says so only after it has read the whole text as one statement.
            catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.UnsupportedPreparedStatement && !_server.IsMariaDb && created.Kind != ObjectKind.View)
            {
                return;
            }
            await _connection.ExecuteAsync(MySqlCommands.Command("DEALLOCATE PREPARE mdbnav_check", ct: ct));
        }

        // A view shares its names with tables.
        private async Task<(ExistingObject?, MySqlObjectKind?)> ReadViewName(string schema, string name, CancellationToken ct)
        {
            if (await _scripts.ReadDefinition(MySqlObjectKind.View, schema, name, ct) is not null)
            {
                return (new ExistingObject("view", null), MySqlObjectKind.View);
            }
            return await _scripts.ReadDefinition(MySqlObjectKind.Table, schema, name, ct) is null
                ? (null, null)
                : (new ExistingObject("table", "It is a table, which is not replaced with a view."), MySqlObjectKind.Table);
        }

        // Procedures and functions have names of their own, but both count as taken: a new routine would stand beside the other.
        // The last value: the script that makes the routine again. Neither server replaces one safely: MySQL can't at all, and MariaDB
        // drops the old one first.
        private async Task<(ExistingObject?, MySqlObjectKind?, string?)> ReadRoutineName(string schema, string name, MySqlSession session, MySqlScriptRules rules,
            CancellationToken ct)
        {
            var procedure = await _scripts.ReadDefinition(MySqlObjectKind.Procedure, schema, name, ct);
            var function = await _scripts.ReadDefinition(MySqlObjectKind.Function, schema, name, ct);
            if (procedure is not null && function is not null)
            {
                return (new ExistingObject("procedure", "A procedure and a function have this name."), null, null);
            }
            if ((procedure ?? function) is not { } routine)
            {
                return (null, null, null);
            }

            string? why = null;
            string? oldDefinition = null;
            if (routine.Text is null)
            {
                why = "This user can't read its definition, so it couldn't be put back if the new one fails.";
            }
            else
            {
                oldDefinition = MySqlDefinitionScript.Build([routine], session);
                // Only comments: a text that the app can't run safely (MySqlDefinitionScript).
                if (MySqlScriptSplitter.Split(oldDefinition, rules).Count == 0)
                {
                    why = "The app can't run its definition, so it couldn't be put back if the new one fails.";
                }
            }
            return (new ExistingObject(routine.Kind == MySqlObjectKind.Procedure ? "procedure" : "function", why), routine.Kind, oldDefinition);
        }

        private static MySqlObjectKind MySqlKind(ObjectKind kind) => kind switch
        {
            ObjectKind.Procedure => MySqlObjectKind.Procedure,
            ObjectKind.Function => MySqlObjectKind.Function,
            _ => MySqlObjectKind.View
        };
    }
}
