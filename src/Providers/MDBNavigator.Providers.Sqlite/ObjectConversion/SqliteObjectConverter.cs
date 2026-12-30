using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;

namespace MDBNavigator.Providers.Sqlite
{
    // Views only: SQLite has neither procedures nor functions of the user's.
    internal sealed class SqliteObjectConverter : IObjectConverter
    {
        internal const string NoRoutines = "SQLite has no procedures or functions.";
        internal const string ReadOnly = "The SQLite files can only be read on this server.";

        private readonly SqliteScriptGenerator _scripts;
        private readonly bool _isReadOnly;

        public SqliteObjectConverter(SqliteScriptGenerator scripts, bool isReadOnly)
        {
            _scripts = scripts;
            _isReadOnly = isReadOnly;
        }

        public async Task<ObjectSource> ReadSource(ObjectKind kind, string schema, string name, CancellationToken ct = default)
        {
            if (kind != ObjectKind.View)
            {
                throw new FeatureNotAvailableException(ServerType.SQLite, DatabaseFeature.Scripts);
            }
            var texts = await _scripts.ViewTexts(schema, name, ct);
            var text = texts[0].Trim();
            return texts.Count > 1 ? ObjectSource.Of(text, "It has triggers, which are not converted.") : ObjectSource.Of(text);
        }

        public async Task<ObjectTarget> ReadTarget(ObjectKind kind, string schema, string name, CancellationToken ct = default)
        {
            var (type, hasTriggers) = await _scripts.NameTaken(schema, name, ct);
            ExistingObject? existing = type switch
            {
                null => null,
                "view" => new ExistingObject(type, hasTriggers ? "It has triggers, which replacing it would drop." : null),
                _ => new ExistingObject(type, $"It is {(type == "index" ? "an" : "a")} {type}, which is not replaced with a view.")
            };
            return new ObjectTarget(kind == ObjectKind.View ? null : NoRoutines, _isReadOnly ? ReadOnly : null, existing,
                new SqliteNewObjectScripts(kind, SqliteIdentifier.Quote(name), existing is { Kind: "view" }));
        }
    }
}
