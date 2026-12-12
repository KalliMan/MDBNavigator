using MDBNavigator.Providers.Abstractions.Schema;

namespace MDBNavigator.Workbench.Application.Schema
{
    public class DatabaseDiagramDto : DbObjectDetailsDtoBase
    {
        public required IReadOnlyList<DiagramTable> Tables { get; set; }
        public required IReadOnlyList<DiagramForeignKey> ForeignKeys { get; set; }
        public required bool Truncated { get; set; }
    }
}
