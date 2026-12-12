using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MDBNavigator.Workbench.Infrastructure.Persistence
{
    public static class WorkbenchDatabase
    {
        // Applies the module's migrations. Call after the accounts database is initialized: that call creates the SQLite
        // file's folder and sets WAL.
        public static async Task InitializeWorkbenchDatabaseAsync(this IServiceProvider services, CancellationToken ct = default)
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<WorkbenchDbContext>();
            await db.Database.MigrateAsync(ct);
        }
    }
}
