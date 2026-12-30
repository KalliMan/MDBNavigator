using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;

namespace MDBNavigator.Providers.MongoDb
{
    // Views only: MongoDB has neither procedures nor functions of the user's that could run here.
    internal sealed class MongoObjectConverter : IObjectConverter
    {
        internal const string NoRoutines = "MongoDB has no procedures or functions here.";
        internal const string ReadOnly = "This connection can only read, so the view can't be created.";
        internal const string NoReplace = "MongoDB can't replace a view. Drop it first, or use another name.";

        private readonly MongoScriptGenerator _scripts;
        private readonly MongoSchemaReader _schema;
        private readonly bool _isFerretDb;
        private readonly bool _isReadOnly;

        public MongoObjectConverter(MongoScriptGenerator scripts, MongoSchemaReader schema, bool isFerretDb, bool isReadOnly)
        {
            _scripts = scripts;
            _schema = schema;
            _isFerretDb = isFerretDb;
            _isReadOnly = isReadOnly;
        }

        public Task<ObjectSource> ReadSource(ObjectKind kind, string schema, string name, CancellationToken ct = default)
            => kind == ObjectKind.View ? _scripts.ReadViewSource(schema, name, ct) : throw new FeatureNotAvailableException(ServerType.MongoDB, DatabaseFeature.Scripts);

        public async Task<ObjectTarget> ReadTarget(ObjectKind kind, string schema, string name, CancellationToken ct = default)
        {
            _scripts.CheckSchema(schema);
            var problem = kind != ObjectKind.View ? NoRoutines
                : _isFerretDb ? MongoScriptGenerator.NoViews
                : MongoCommandReader.IsCollectionName(name) ? null : MongoCommandReader.BadCollectionName;

            ExistingObject? existing = null;
            if (problem is null)
            {
                try
                {
                    var found = await MongoErrors.Run(() => _schema.DescribeAsync(name, ct));
                    existing = new ExistingObject(found.IsView ? "view" : "collection", NoReplace);
                }
                catch (DatabaseObjectNotFoundException)
                {
                    // The name is free.
                }
            }
            return new ObjectTarget(problem, _isReadOnly ? ReadOnly : null, existing, new MongoNewObjectScripts(kind, name));
        }
    }
}
