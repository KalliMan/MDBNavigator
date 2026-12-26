namespace MDBNavigator.Providers.Abstractions.Queries
{
    // What a run may have changed in the tree, whether it ended well or not (QueryStreamStats.ChangedObjects). Name: of a table, view or
    // collection in the run's own database.
    public sealed record ChangedObject(string Name, ObjectChange Change);

    public enum ObjectChange
    {
        // It was made, dropped or renamed: the list of objects is another one now.
        List,
        // Its indexes, say. The object may be new too: MongoDB makes a collection for an index.
        Definition,
        // What is in it. Interesting for the tree only when it doesn't know the object: MongoDB makes a collection for a document.
        Contents
    }
}
