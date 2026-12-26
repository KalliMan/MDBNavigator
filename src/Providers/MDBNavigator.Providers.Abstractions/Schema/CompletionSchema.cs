using System.Text.Json.Serialization;

namespace MDBNavigator.Providers.Abstractions.Schema
{
    // Every name the editor's completion needs for one database, in one answer.
    public class CompletionSchema
    {
        // The schemas an unqualified name is looked up in, in order (current_schemas(false)).
        public required IReadOnlyList<string> SearchPath { get; init; }
        public required IReadOnlyList<string> Schemas { get; init; }
        public required IReadOnlyList<CompletionRelation> Relations { get; init; }
        public required IReadOnlyList<CompletionFunction> Functions { get; init; }
        // Whether names that differ only in case (Film, film) are two names. In PostgreSQL's catalog they always are.
        public bool CaseSensitive { get; init; } = true;
        // True when a cap cut the lists.
        public required bool Truncated { get; init; }
        // SQLite only: columns of views are missing for a reason that passes (the server was busy, or it took too long), so it is worth asking
        // again soon.
        public bool ColumnsMissingForNow { get; init; }
    }

    public class CompletionRelation
    {
        public required string Schema { get; init; }
        public required string Name { get; init; }
        // MongoDB only: how a command begins that is about it, "db.films" or "db.getCollection(\"my-films\")". The server knows the rule, so the
        // editor has none of its own.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Written { get; init; }
        // "table" (ordinary, partitioned, foreign) or "view" (view, materialized view).
        public required string Kind { get; init; }
        public required IReadOnlyList<CompletionColumn> Columns { get; init; }
        // It has columns, but which isn't known (SQLite: a view that can't be read, or not safely). Not in the API's answer.
        [JsonIgnore]
        public bool ColumnsUnknown { get; init; }
    }

    public class CompletionColumn
    {
        public required string Name { get; init; }
        public required string DataType { get; init; }
        // MongoDB only: the name as a key in a command, where it needs quotes: "\"address.city\"".
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Written { get; init; }
        // The name can hold a value (SQLite calls a view's column by its expression), so it stays on this server and in the user's editor.
        // Not in the API's answer.
        [JsonIgnore]
        public bool NotForAssistant { get; init; }
    }

    public class CompletionFunction
    {
        public required string Schema { get; init; }
        public required string Name { get; init; }
        // "function" or "procedure"; from SQL Server also "synonym", which a plain name can mean instead of a table.
        public required string Kind { get; init; }
    }
}
