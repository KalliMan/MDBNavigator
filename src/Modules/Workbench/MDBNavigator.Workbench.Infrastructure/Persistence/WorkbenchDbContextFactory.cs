using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MDBNavigator.Workbench.Infrastructure.Persistence
{
    // Used only by the EF Core tools (dotnet ef migrations add), so they don't depend on how the API is configured.
    public class WorkbenchDbContextFactory : IDesignTimeDbContextFactory<WorkbenchDbContext>
    {
        public WorkbenchDbContext CreateDbContext(string[] args)
        {
            var options = new DbContextOptionsBuilder<WorkbenchDbContext>();
            WorkbenchDbContext.Configure(options, "Data Source=design-time.db");
            return new WorkbenchDbContext(options.Options);
        }
    }
}
