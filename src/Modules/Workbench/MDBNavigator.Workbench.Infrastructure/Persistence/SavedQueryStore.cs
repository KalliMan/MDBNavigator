using MDBNavigator.Workbench.Application.SavedQueries;
using MDBNavigator.Workbench.Domain;
using MDBNavigator.SharedKernel.Errors;
using Microsoft.EntityFrameworkCore;

namespace MDBNavigator.Workbench.Infrastructure.Persistence
{
    public class SavedQueryStore : ISavedQueryStore
    {
        private readonly WorkbenchDbContext _db;

        public SavedQueryStore(WorkbenchDbContext db)
        {
            _db = db;
        }

        public async Task<IReadOnlyList<SavedQuery>> ListAsync(string ownerId, CancellationToken cancellationToken)
            => await _db.SavedQueries.AsNoTracking()
                .Where(q => q.OwnerId == ownerId)
                .OrderBy(q => q.NormalizedName).ThenBy(q => q.Name)
                .ToListAsync(cancellationToken);

        public Task<SavedQuery?> FindAsync(string ownerId, Guid id, CancellationToken cancellationToken)
            => _db.SavedQueries.FirstOrDefaultAsync(q => q.Id == id && q.OwnerId == ownerId, cancellationToken);

        public Task<int> CountAsync(string ownerId, CancellationToken cancellationToken)
            => _db.SavedQueries.CountAsync(q => q.OwnerId == ownerId, cancellationToken);

        // The null check is written out, so the intent doesn't rest on EF's null semantics for "q.Id != exceptId".
        public Task<bool> NameExistsAsync(string ownerId, string normalizedName, Guid? exceptId, CancellationToken cancellationToken)
            => _db.SavedQueries.AnyAsync(
                q => q.OwnerId == ownerId && q.NormalizedName == normalizedName && (exceptId == null || q.Id != exceptId.Value),
                cancellationToken);

        public async Task AddAsync(SavedQuery query, CancellationToken cancellationToken)
        {
            _db.SavedQueries.Add(query);
            await SaveChangesAsync(cancellationToken);
        }

        // The handlers check the name first, but two requests can pass that check at the same moment; the unique index on
        // (owner, normalized name) then refuses the second. Asking again tells that apart from any other failure without
        // reading the database's error codes, and the handler turns it into its usual 409.
        public async Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                foreach (var saved in ex.Entries.Select(e => e.Entity).OfType<SavedQuery>())
                {
                    if (await NameExistsAsync(saved.OwnerId, saved.NormalizedName, saved.Id, cancellationToken))
                    {
                        throw new NameTakenException(ex);
                    }
                }
                throw;
            }
        }

        public async Task<bool> DeleteAsync(string ownerId, Guid id, CancellationToken cancellationToken)
            => await _db.SavedQueries.Where(q => q.Id == id && q.OwnerId == ownerId).ExecuteDeleteAsync(cancellationToken) > 0;
    }
}
