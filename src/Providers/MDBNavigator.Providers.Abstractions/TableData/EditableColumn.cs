using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.Abstractions.TableData
{
    // One column of a table opened for editing.
    public class EditableColumn
    {
        public required string Name { get; init; }
        // format_type with the modifier, for display ("character varying(50)").
        public required string DataTypeName { get; init; }
        public required DbTypeCategory Category { get; init; }
        public required bool IsNullable { get; init; }
        // 1-based position in the primary key; null when not part of it.
        public int? KeyPosition { get; init; }
        // A DEFAULT, an identity or a generated column: leaving it out of an INSERT does not make it NULL.
        public required bool HasDefault { get; init; }
        // null when the column can be written.
        public ColumnReadOnlyReason? ReadOnly { get; init; }
    }
}
