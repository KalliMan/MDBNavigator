namespace MDBNavigator.Providers.Abstractions
{
    // One provider's describer. Each provider registers its own; DatabaseErrorDescribers asks the one that recognises
    // the exception.
    public interface IProviderErrorDescriber : IDatabaseErrorDescriber
    {
        // Whether the exception comes from this provider's driver (PostgreSQL: NpgsqlException and what derives from it).
        // Only then are the other methods asked.
        bool Recognises(Exception exception);
    }
}
