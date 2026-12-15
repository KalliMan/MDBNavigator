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
    }

    public class CompletionRelation
    {
        public required string Schema { get; init; }
        public required string Name { get; init; }
        // "table" (ordinary, partitioned, foreign) or "view" (view, materialized view).
        public required string Kind { get; init; }
        public required IReadOnlyList<CompletionColumn> Columns { get; init; }
    }

    public class CompletionColumn
    {
        public required string Name { get; init; }
        public required string DataType { get; init; }
    }

    public class CompletionFunction
    {
        public required string Schema { get; init; }
        public required string Name { get; init; }
        // "function" or "procedure"; from SQL Server also "synonym", which a plain name can mean instead of a table.
        public required string Kind { get; init; }
    }
}
