using MDBNavigator.SharedKernel.UserData;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MDBNavigator.Workbench.Infrastructure.Persistence
{
    // Saved queries of a deleted account. (Its running queries are stopped by RunningQueriesCleanup.)
    public class WorkbenchUserData : IUserDataEraser
    {
        private readonly WorkbenchDbContext _db;
        private readonly ILogger<WorkbenchUserData> _logger;

        public WorkbenchUserData(WorkbenchDbContext db, ILogger<WorkbenchUserData> logger)
        {
            _db = db;
            _logger = logger;
        }

        // Saved queries have no foreign key to users (see WorkbenchDbContext), so they are removed here.
        public async Task EraseAsync(string userId, CancellationToken cancellationToken)
        {
            var saved = await _db.SavedQueries.Where(q => q.OwnerId == userId).ExecuteDeleteAsync(cancellationToken);

            // No user id or email in the log: it's personal data. Nor any query text.
            _logger.LogInformation("Removed {SavedQueries} saved queries of a deleted account", saved);
        }
    }
}
