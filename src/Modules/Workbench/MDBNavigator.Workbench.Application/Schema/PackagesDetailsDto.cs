using MDBNavigator.Providers.Abstractions.Schema;

namespace MDBNavigator.Workbench.Application.Schema
{
    public class PackagesDetailsDto : DbObjectDetailsDtoBase
    {
        public required IEnumerable<DbPackage> Packages { get; set; }
    }
}
