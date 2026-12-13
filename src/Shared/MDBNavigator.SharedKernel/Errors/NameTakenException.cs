namespace MDBNavigator.SharedKernel.Errors
{
    // A store refused a save because the owner already has one with that name: the unique index caught a request that
    // passed the handler's own name check at the same moment as another one (a double-click on Save is enough). A
    // ConflictException, so it is a 409 even where nothing catches it; the handlers catch it to give their usual message.
    public class NameTakenException : ConflictException
    {
        public NameTakenException(Exception innerException) : base("That name is already taken.", innerException) { }
    }
}
