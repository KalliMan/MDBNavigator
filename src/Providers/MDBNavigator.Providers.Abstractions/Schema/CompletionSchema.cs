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
        // Columns are missing for a reason that passes, so it is worth asking again soon. SQLite: those of views (the server was busy, or it
        // took too long). MongoDB: the fields of collections, while other users' lists were being read.
        public bool ColumnsMissingForNow { get; init; }
        // Oracle only: the names of this answer that a statement must write in double quotes. The server knows the rule, so the editor has
        // none of its own.
        public IReadOnlyList<string>? NamesInQuotes { get; init; }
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
        // One of the tables a partitioned table is stored in (PostgreSQL only, as DbTable.IsPartition): the partitioned table has its rows
        // too. Not in the API's answer.
        [JsonIgnore]
        public bool IsPartition { get; init; }
    }

    public class CompletionColumn
    {
        public required string Name { get; init; }
        public required string DataType { get; init; }
        // The name can hold a value (SQLite calls a view's column by its expression), so it stays on this server and in the user's editor.
        // Not in the API's answer.
        [JsonIgnore]
        public bool NotForAssistant { get; init; }
    }

    public class CompletionFunction
    {
        public required string Schema { get; init; }
        public required string Name { get; init; }
        // "function" or "procedure"; from SQL Server also "synonym", which a plain name can mean instead of a table; from Oracle also "package".
        public required string Kind { get; init; }
        // Of a package only: what can be called in it from outside.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<CompletionMember>? Members { get; init; }
    }

    public class CompletionMember
    {
        public required string Name { get; init; }
        // "function" or "procedure". Several with one name count once, as a function when one of them is.
        public required string Kind { get; init; }
    }
}
