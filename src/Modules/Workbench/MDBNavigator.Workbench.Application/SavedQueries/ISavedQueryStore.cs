using MDBNavigator.Workbench.Domain;

namespace MDBNavigator.Workbench.Application.SavedQueries
{
    // The saved queries in the app database. Every method takes the owner, so one user can never read or change
    // another user's rows, even with a known id.
    public interface ISavedQueryStore
    {
        // Ordered by name, ignoring case. Not tracked.
        Task<IReadOnlyList<SavedQuery>> ListAsync(string ownerId, CancellationToken cancellationToken);

        // Tracked: change it and call SaveChangesAsync. Null when it doesn't exist or belongs to someone else.
        Task<SavedQuery?> FindAsync(string ownerId, Guid id, CancellationToken cancellationToken);

        Task<int> CountAsync(string ownerId, CancellationToken cancellationToken);

        // exceptId: the query being renamed, which may keep its own name.
        Task<bool> NameExistsAsync(string ownerId, string normalizedName, Guid? exceptId, CancellationToken cancellationToken);

        // Both throw NameTakenException when the owner already has one with this name (another request saved it after
        // the handler's NameExistsAsync).
        Task AddAsync(SavedQuery query, CancellationToken cancellationToken);

        Task SaveChangesAsync(CancellationToken cancellationToken);

        // False when it doesn't exist or belongs to someone else.
        Task<bool> DeleteAsync(string ownerId, Guid id, CancellationToken cancellationToken);
    }
}
