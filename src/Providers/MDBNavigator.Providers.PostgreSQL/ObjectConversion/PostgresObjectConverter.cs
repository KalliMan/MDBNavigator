using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;
using Npgsql;
using System.Text;

namespace MDBNavigator.Providers.PostgreSQL
{
    internal sealed class PostgresObjectConverter : IObjectConverter
    {
        // NAMEDATALEN - 1: PostgreSQL cuts a longer name without a word.
        private const int MaxNameBytes = 63;

        private readonly NpgsqlConnection _connection;
        private readonly PostgresScriptGenerator _scripts;

        public PostgresObjectConverter(NpgsqlConnection connection)
        {
            _connection = connection;
            _scripts = new PostgresScriptGenerator(connection);
        }

        public async Task<ObjectSource> ReadSource(ObjectKind kind, string schema, string name, CancellationToken ct = default)
        {
            if (kind == ObjectKind.View)
            {
                return ObjectSource.Of(await _scripts.GetViewDefinition(schema, name, ct));
            }

            // Only those of the asked kind: a procedure and a function can share a name (with other parameters).
            var routines = (await _connection.QueryAsync<(string Definition, string Language)>(PostgresCommands.Command(
                @"SELECT pg_get_functiondef(p.oid) AS Definition, l.lanname AS Language
                  FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace JOIN pg_language l ON l.oid = p.prolang
                  WHERE n.nspname = @Schema AND p.proname = @Name AND p.prokind = @Kind
                  ORDER BY p.oid",
                new { Schema = schema, Name = name, Kind = kind == ObjectKind.Procedure ? "p" : "f" }, ct))).ToList();

            if (routines.Count == 0)
            {
                throw new DatabaseObjectNotFoundException($"Routine {schema}.{name} was not found.");
            }
            if (routines.Count > 1)
            {
                return ObjectSource.NotRead($"{schema}.{name} has {routines.Count} definitions with different parameters. Open them with Query Definition and convert one by hand.");
            }
            var (definition, language) = routines[0];
            return language is "sql" or "plpgsql"
                ? ObjectSource.Of(definition.TrimEnd())
                : ObjectSource.NotRead($"{schema}.{name} is written in {language}, not in SQL.");
        }

        public async Task<ObjectTarget> ReadTarget(ObjectKind kind, string schema, string name, CancellationToken ct = default)
        {
            var qualified = $"{PostgresNewObjectScripts.Quote(schema)}.{PostgresNewObjectScripts.Quote(name)}";
            var problem = Encoding.UTF8.GetByteCount(name) > MaxNameBytes
                ? $"The name is too long: PostgreSQL takes at most {MaxNameBytes} bytes, and would cut the rest."
                : null;

            var (existing, drop) = kind == ObjectKind.View
                ? await ReadRelation(qualified, schema, name, ct)
                : await ReadRoutine(qualified, schema, name, ct);

            return new ObjectTarget(problem, null, existing, new PostgresNewObjectScripts(kind, qualified, drop));
        }

        // A view shares its names with tables, indexes, sequences and types of rows.
        private async Task<(ExistingObject?, string?)> ReadRelation(string qualified, string schema, string name, CancellationToken ct)
        {
            var relkind = await _connection.QueryFirstOrDefaultAsync<string?>(PostgresCommands.Command(
                @"SELECT c.relkind::text FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                  WHERE n.nspname = @Schema AND c.relname = @Name", new { Schema = schema, Name = name }, ct));
            if (relkind is null)
            {
                return (null, null);
            }
            if (relkind == "v")
            {
                return (new ExistingObject("view", null), $"DROP VIEW {qualified}");
            }
            var kind = relkind switch
            {
                "r" or "p" => "table",
                "m" => "materialized view",
                "f" => "foreign table",
                "i" or "I" => "index",
                "S" => "sequence",
                "c" => "type",
                _ => "relation"
            };
            return (new ExistingObject(kind, $"It is a {kind}, which is not replaced with a view."), null);
        }

        private async Task<(ExistingObject?, string?)> ReadRoutine(string qualified, string schema, string name, CancellationToken ct)
        {
            var routines = (await _connection.QueryAsync<(string Kind, string Arguments)>(PostgresCommands.Command(
                @"SELECT p.prokind::text AS Kind, pg_get_function_identity_arguments(p.oid) AS Arguments
                  FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
                  WHERE n.nspname = @Schema AND p.proname = @Name ORDER BY p.oid", new { Schema = schema, Name = name }, ct))).ToList();
            if (routines.Count == 0)
            {
                return (null, null);
            }
            var (prokind, arguments) = routines[0];
            var kind = prokind switch { "p" => "procedure", "a" => "aggregate function", "w" => "window function", _ => "function" };
            if (routines.Count > 1)
            {
                return (new ExistingObject(kind, $"There are {routines.Count} definitions with this name and different parameters, so none is replaced."), null);
            }
            if (prokind is "a" or "w")
            {
                return (new ExistingObject(kind, $"It is {(prokind == "a" ? "an" : "a")} {kind}, which is not replaced."), null);
            }
            return (new ExistingObject(kind, null), $"DROP {(prokind == "p" ? "PROCEDURE" : "FUNCTION")} {qualified}({arguments})");
        }
    }
}
