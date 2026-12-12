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
        // "function" or "procedure".
        public required string Kind { get; init; }
    }
}
