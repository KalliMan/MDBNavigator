using MDBNavigator.Providers.Abstractions.ObjectConversion;

namespace MDBNavigator.Providers.Abstractions
{
    // For Convert to… (roadmap 2.12): the definition of an object as the AI service gets it, and what the target holds under a name.
    public interface IObjectConverter
    {
        // DatabaseObjectNotFoundException when it doesn't exist.
        Task<ObjectSource> ReadSource(ObjectKind kind, string schema, string name, CancellationToken ct = default);

        Task<ObjectTarget> ReadTarget(ObjectKind kind, string schema, string name, CancellationToken ct = default);

        // Runs none of the object's own code, and leaves nothing, or says what it couldn't remove (Oracle). Throws the server's own error when the text isn't one statement
        // (MySQL, MariaDB), or when Oracle would create the object all the same, with mistakes. Elsewhere INewObjectScripts.Read is enough.
        Task CheckStatement(NewObject created, CancellationToken ct = default) => Task.CompletedTask;
    }

    // Statement: one CREATE with the target's name written into it, without an ending semicolon.
    public sealed record NewObject(ObjectKind Kind, string Statement)
    {
        // A view gives a view; a procedure or function gives either of the two (some can't be the same kind elsewhere).
        public static bool IsAllowed(ObjectKind asked, ObjectKind made) => asked == ObjectKind.View ? made == ObjectKind.View : made != ObjectKind.View;

        // For the user: the text of INewObjectScripts.Read when the text is something else.
        public static InvalidScriptException NotOneCreate(ObjectKind asked) => new(
            $"The AI's answer isn't one CREATE statement for a {(asked == ObjectKind.View ? "view" : "procedure or function")}, so the app can't create it. You can open it as a script.");
    }

    // Bound to the kind, schema and name of its ReadTarget. Needs no connection.
    public interface INewObjectScripts
    {
        // The object's full name as the statement must write it.
        string QualifiedName { get; }

        // InvalidScriptException, with a sentence for the user, when the text isn't exactly one CREATE of an allowed kind.
        NewObject Read(string text);

        // For the editor: the comments, then the statement so that it runs in a tab (GO, DELIMITER, a semicolon).
        string ForEditor(NewObject created, bool replace, IReadOnlyList<string> comments);

        // For the app to run. replace: only when ReadTarget found something that can be replaced.
        CreateSteps ForCreate(NewObject created, bool replace);
    }
}
