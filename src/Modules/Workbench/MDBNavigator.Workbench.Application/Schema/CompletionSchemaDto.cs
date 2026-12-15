using MDBNavigator.Providers.Abstractions.Schema;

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
    }
}
