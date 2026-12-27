namespace MDBNavigator.Connections.Application
{
    // What the signed-in user may do with a connection they open. The API answers: it knows who asks.
    public interface IConnectionAccess
    {
        // True for a guest of the public demo: ConnectionSettings.IsReadOnly of all their connections.
        bool MayOnlyRead { get; }
    }
}
