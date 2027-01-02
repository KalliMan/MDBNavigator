using MDBNavigator.Providers.Abstractions.Schema;
using System.Text.Json.Serialization;

namespace MDBNavigator.Workbench.Application.Schema
{
    public class CompletionSchemaDto : DbObjectDetailsDtoBase
    {
        public required IReadOnlyList<string> SearchPath { get; set; }
        public required IReadOnlyList<string> Schemas { get; set; }
        public required IReadOnlyList<CompletionRelation> Relations { get; set; }
        public required IReadOnlyList<CompletionFunction> Functions { get; set; }
        public required bool CaseSensitive { get; set; }
        public required bool Truncated { get; set; }
        // Left out unless it is true.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool ColumnsMissingForNow { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<string>? NamesInQuotes { get; set; }
    }
}
