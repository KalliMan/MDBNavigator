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
            ExistingObject? existing = null;
            MySqlObjectKind? existingKind = null;
            // A longer name can't be asked for: the server answers with an error.
            if (problem is null)
            {
                if (kind == ObjectKind.View)
                {
                    (existing, existingKind) = await ReadViewName(schema, name, ct);
                }
                else
                {
                    (existing, existingKind) = await ReadRoutineName(schema, name, ct);
                }
            }

            var mode = await _connection.ExecuteScalarAsync<string>(MySqlCommands.Command("SELECT @@sql_mode", ct: ct));
            return new ObjectTarget(problem, null, existing,
                new MySqlNewObjectScripts(kind, QuoteInput(name, nameof(name)), MySqlScriptRules.From(mode ?? "", _server.IsMariaDb), existingKind));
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
        private async Task<(ExistingObject?, MySqlObjectKind?)> ReadRoutineName(string schema, string name, CancellationToken ct)
        {
            var procedure = await _scripts.ReadDefinition(MySqlObjectKind.Procedure, schema, name, ct);
            var function = await _scripts.ReadDefinition(MySqlObjectKind.Function, schema, name, ct);
            if (procedure is not null && function is not null)
            {
                return (new ExistingObject("procedure", "A procedure and a function have this name."), null);
            }
            if ((procedure ?? function) is not { } routine)
            {
                return (null, null);
            }
            var why = routine.Text is null && !_server.IsMariaDb
                ? "This user can't read its definition, so it couldn't be put back if the new one fails."
                : null;
            return (new ExistingObject(routine.Kind == MySqlObjectKind.Procedure ? "procedure" : "function", why), routine.Kind);
        }

        private static MySqlObjectKind MySqlKind(ObjectKind kind) => kind switch
        {
            ObjectKind.Procedure => MySqlObjectKind.Procedure,
            ObjectKind.Function => MySqlObjectKind.Function,
            _ => MySqlObjectKind.View
        };
    }
}
