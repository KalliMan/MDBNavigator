using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;
using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb
{
    // The AI's text is read as data (MongoScript.Read), never evaluated, and the app writes the command again from what was read.
    internal sealed class MongoNewObjectScripts : INewObjectScripts
    {
        private readonly ObjectKind _kind;

        public MongoNewObjectScripts(ObjectKind kind, string name)
        {
            _kind = kind;
            QualifiedName = name;
        }

        public string QualifiedName { get; }

        public NewObject Read(string text)
        {
            var read = MongoScript.Read(text);
            if (_kind != ObjectKind.View || read.Failure is not null || read.Statements is not [{ Command: MongoCreateView view }])
            {
                throw NewObject.NotOneCreate(_kind);
            }
            var written = new MongoTreeScript().Command("db.createView", QualifiedName, view.Source, new BsonArray(view.Pipeline)).ToString();
            // A comment: the writer found that the command can't be written here as it was read.
            if (written.StartsWith("//", StringComparison.Ordinal))
            {
                throw NewObject.NotOneCreate(_kind);
            }
            return new NewObject(ObjectKind.View, written);
        }

        // There is nothing to replace: MongoDB can't replace a view.
        public string ForEditor(NewObject created, bool replace, IReadOnlyList<string> comments)
        {
            var script = new MongoTreeScript();
            foreach (var comment in comments)
            {
                script.Comment(comment);
            }
            var head = script.ToString();
            return head.Length == 0 ? created.Statement : head + "\n" + created.Statement;
        }

        public CreateSteps ForCreate(NewObject created, bool replace) => new([created.Statement]);
    }
}
