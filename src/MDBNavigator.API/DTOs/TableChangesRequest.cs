using MDBNavigator.Providers.Abstractions.TableData;
using MDBNavigator.Workbench.Application.TableData;
using System.Text.Json.Serialization;

namespace MDBNavigator.API.DTOs
{
    // The changes to review or apply to one table. Values are text, as PostgreSQL writes them.
    public record TableChangesRequest
    {
        public required string Database { get; init; }
        public required string Schema { get; init; }
        public required string Table { get; init; }
        public required IReadOnlyList<TableChangeRequest> Changes { get; init; }
    }

    public record TableChangeRequest
    {
        // "Insert", "Update" or "Delete"; anything else is refused when the body is read.
        [JsonConverter(typeof(JsonStringEnumConverter<TableChangeKind>))]
        public required TableChangeKind Kind { get; init; }
        // Update and delete: the row's primary key values as loaded, in key order.
        public IReadOnlyList<string>? Key { get; init; }
        public required IReadOnlyList<CellChangeRequest> Cells { get; init; }

        public TableChangeInput ToInput() => new(Kind, Key, Cells.Select(c => new CellChangeInput(c.Column, c.Value, c.Original)).ToList());
    }

    public record CellChangeRequest
    {
        public required string Column { get; init; }
        public string? Value { get; init; }
        public string? Original { get; init; }
    }
}
