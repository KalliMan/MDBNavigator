using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;
using Microsoft.Data.SqlClient;
using static MDBNavigator.Providers.SqlServer.SqlServerIdentifier;

namespace MDBNavigator.Providers.SqlServer
{
    internal sealed class SqlServerObjectConverter : IObjectConverter
    {
        private const int MaxNameLength = 128;

        private readonly SqlConnection _connection;

        public SqlServerObjectConverter(SqlConnection connection)
        {
            _connection = connection;
        }

        public async Task<ObjectSource> ReadSource(ObjectKind kind, string schema, string name, CancellationToken ct = default)
        {
            var types = kind switch
            {
                ObjectKind.Procedure => SqlServerScriptGenerator.ProcedureTypes,
                ObjectKind.Function => SqlServerScriptGenerator.FunctionTypes,
                _ => "'V'"
            };
            var module = await SqlServerScriptGenerator.ReadModuleAsync(_connection, types, schema, name, ct)
                ?? throw new DatabaseObjectNotFoundException($"{kind} {schema}.{name} was not found.");
            if (SqlServerModuleScript.WhyNotShown(module) is { } why)
            {
                return ObjectSource.NotRead(why);
            }

            var facts = new List<string>();
            if (!module.UsesQuotedIdentifier) facts.Add("QUOTED_IDENTIFIER is OFF for it: text in double quotes is a string.");
            if (!module.UsesAnsiNulls) facts.Add("ANSI_NULLS is OFF for it: = NULL is true for NULL.");
            return new ObjectSource(module.Definition!.TrimEnd(), null, facts);
        }

        public async Task<ObjectTarget> ReadTarget(ObjectKind kind, string schema, string name, CancellationToken ct = default)
        {
            var qualified = $"{QuoteInput(schema, nameof(schema))}.{QuoteInput(name, nameof(name))}";
            var problem = name.Length > MaxNameLength ? $"The name is too long: SQL Server takes at most {MaxNameLength} characters." : null;

            // Everything in a schema of sys.objects shares one set of names.
            var found = await _connection.QueryFirstOrDefaultAsync<(string Type, bool HasIndexes)?>(SqlServerCommands.Command(@"
SELECT RTRIM(o.type) AS Type,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id = o.object_id AND i.type > 0) THEN 1 ELSE 0 END AS bit) AS HasIndexes
FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id
WHERE s.name = @Schema AND o.name = @Name;", new { Schema = schema, Name = name }, ct));

            var existing = found is { } old ? Existing(kind, old.Type, old.HasIndexes) : null;
            return new ObjectTarget(problem, null, existing, new SqlServerNewObjectScripts(kind, qualified, found?.Type));
        }

        // type: sys.objects.type.
        internal static ExistingObject Existing(ObjectKind asked, string type, bool hasIndexes)
        {
            var kind = type switch
            {
                "U" => "table",
                "V" => "view",
                "P" or "PC" => "procedure",
                "FN" or "IF" or "TF" or "FS" or "FT" => "function",
                "SN" => "synonym",
                "SO" => "sequence",
                "TR" or "TA" => "trigger",
                "PK" or "UQ" or "F" or "C" or "D" => "constraint",
                _ => "object"
            };
            var why = type switch
            {
                "PC" or "FS" or "FT" => "It is a CLR module, which is not replaced.",
                "V" when asked == ObjectKind.View => hasIndexes ? "It has indexes, which replacing it would drop." : null,
                "P" or "FN" or "IF" or "TF" when asked != ObjectKind.View => null,
                _ => $"It is {(kind == "object" ? "an" : "a")} {kind}, which is not replaced with {(asked == ObjectKind.View ? "a view" : "a procedure or function")}."
            };
            return new ExistingObject(kind, why);
        }
    }
}
