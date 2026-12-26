using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.MongoDb
{
    // How a collection is named in a script: db.films, or db.getCollection("my-films") when its name isn't a plain word. The texts are also
    // taken along to mongosh, so a word that is a method there isn't plain either: db.stats.find() reads the collection "stats" here, and
    // fails there. A keyword (db.class) is fine in both.
    internal static partial class MongoNames
    {
        // The methods that db or a collection has in mongosh 2.5, and what every object has in JavaScript. Names that begin with "_" are
        // never plain: mongosh keeps them for itself.
        private static readonly HashSet<string> Methods = new((
            "adminCommand aggregate analyzeShardKey auth bulkWrite changeUserPassword checkMetadataConsistency cloneCollection cloneDatabase commandHelp " +
            "compactStructuredEncryptionData configureQueryAnalyzer constructor convertToCapped copyDatabase count countDocuments createCollection " +
            "createEncryptedCollection createIndex createIndexes createRole createSearchIndex createSearchIndexes createUser createView currentOp dataSize " +
            "deleteMany deleteOne distinct drop dropAllRoles dropAllUsers dropDatabase dropIndex dropIndexes dropRole dropSearchIndex dropUser ensureIndex " +
            "estimatedDocumentCount exists explain find findAndModify findOne findOneAndDelete findOneAndReplace findOneAndUpdate fsyncLock fsyncUnlock " +
            "getCollection getCollectionInfos getCollectionNames getDB getFullName getIndexKeys getIndexSpecs getIndexes getIndices getLastError " +
            "getLastErrorObj getLogComponents getMongo getName getPlanCache getProfilingStatus getReplicationInfo getRole getRoles getSearchIndexes " +
            "getShardDistribution getShardLocation getShardVersion getSiblingDB getUser getUsers grantPrivilegesToRole grantRolesToRole grantRolesToUser " +
            "hasOwnProperty hello help hideIndex hostInfo initializeOrderedBulkOp initializeUnorderedBulkOp insert insertMany insertOne isCapped isMaster " +
            "isPrototypeOf killOp latencyStats listCommands logout mapReduce printCollectionStats printReplicationInfo printSecondaryReplicationInfo " +
            "printShardingStatus printSlaveReplicationInfo propertyIsEnumerable reIndex remove renameCollection replaceOne revokePrivilegesFromRole " +
            "revokeRolesFromRole revokeRolesFromUser rotateCertificates runCommand serverBits serverBuildInfo serverCmdLineOpts serverStatus setLogLevel " +
            "setProfilingLevel setSecondaryOk shutdownServer sql stats storageSize toLocaleString toString totalIndexSize totalSize unhideIndex update " +
            "updateMany updateOne updateRole updateSearchIndex updateUser validate valueOf version watch").Split(' '), StringComparer.Ordinal);

        // The beginning of a command. The name is one that a collection can have (MongoCommandReader.IsCollectionName).
        internal static string Collection(string name) => IsPlain(name) ? $"db.{name}" : $"db.getCollection({MongoLiterals.Text(name)})";

        // db.fs.files is the collection "fs.files".
        private static bool IsPlain(string name) => PlainWords().IsMatch(name) && !name.Split('.').Any(Methods.Contains);

        [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)*\z", RegexOptions.CultureInvariant)]
        private static partial Regex PlainWords();
    }
}
