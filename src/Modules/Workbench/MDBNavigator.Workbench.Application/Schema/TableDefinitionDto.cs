using MDBNavigator.Providers.Abstractions.Schema;
using System.Text.Json.Serialization;

namespace MDBNavigator.Workbench.Application.Schema
{
    public class TableDefinitionDto
    {
        public required string ConnectionId { get; set; }
        public required string DatabaseName { get; set; }
        public required string DatabaseSchema { get; set; }
        public required string Name { get; set; }
        public required IEnumerable<TableColumn> Columns { get; set; }
        public IEnumerable<TableIndex>? Indexes { get; set; }
        public IEnumerable<TableConstraint>? Constraints { get; set; }
        // MongoDB: from how many documents the columns were read. Not in the answer for a table with columns of its own.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? SampleSize { get; set; }
    }
}
