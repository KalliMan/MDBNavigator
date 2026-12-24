using MDBNavigator.Providers.Abstractions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite
{
    // A file of the folder, by the name the users see.
    internal sealed record SqliteFile(string Name, string Path);

    // The one folder whose files are the databases of a SQLite connection (Sqlite:Folder). It stands where another server type has
    // the connection guard: a name from the browser is only ever compared with the names in the folder, never used as a path.
    public sealed class SqliteFolder
    {
        // As long as a database name may be in a request (SavedConnectionLimits.DatabaseNameMaxLength).
        public const int NameMaxLength = 128;

        private static readonly string[] Extensions = [".db", ".sqlite", ".sqlite3"];

        private readonly string _path;
        private readonly IReadOnlyCollection<string> _refusedTables;
        private readonly bool _allowWrites;
        private readonly ILogger<SqliteFolder> _logger;

        // path: absolute. Throws when it isn't there, so a typo stops the app at startup and not the first user.
        // refusedTables: a file with all of these tables is the app's own database: never listed, never opened.
        public SqliteFolder(string path, IReadOnlyCollection<string> refusedTables, ILogger<SqliteFolder> logger, bool allowWrites = false)
        {
            if (!Directory.Exists(path))
            {
                throw new InvalidOperationException($"Sqlite:Folder '{path}' is not a folder this app can see.");
            }
            _path = path;
            _refusedTables = refusedTables;
            _logger = logger;
            _allowWrites = allowWrites;
            logger.LogInformation(allowWrites
                ? "SQLite: files from {Folder}; every user may change every file (Sqlite:AllowWrites)"
                : "SQLite: files from {Folder}, read-only", path);
        }

        // Stops the app when its own database is in the folder: a clear message for the administrator. What makes sure that nobody
        // reads the accounts and the saved connections is the check on every open (refusedTables).
        // One folder can be written in many ways (a link, a short name, a network path, one Docker volume mounted twice), so the two
        // paths aren't compared: a file made in one folder must not show up in the other.
        public void RefuseAppDatabase(string appDatabasePath)
        {
            // SQLite follows a link to the file and keeps the database, and the files next to it, where the link leads.
            var file = new FileInfo(appDatabasePath);
            var directory = (file.LinkTarget is null ? file : (FileInfo)file.ResolveLinkTarget(returnFinalTarget: true)!).DirectoryName!;
            // Before the first start there is none, and then it isn't this folder, which exists.
            if (!Directory.Exists(directory))
            {
                return;
            }

            var probe = $".mdbnavigator-{Guid.NewGuid():N}.tmp";
            using var probeFile = new FileStream(Path.Combine(directory, probe),
                new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.ReadWrite | FileShare.Delete, Options = FileOptions.DeleteOnClose });
            if (File.Exists(Path.Combine(_path, probe)))
            {
                throw new InvalidOperationException(
                    $"Sqlite:Folder '{_path}' holds the app's own database ({Path.GetFileName(appDatabasePath)}), with its accounts and saved connections. Use a folder of its own.");
            }
        }

        // The names of the folder's databases, for the tree and the query bar.
        internal IReadOnlyList<string> Databases(CancellationToken ct = default)
        {
            var names = new List<string>();
            foreach (var file in Files())
            {
                ct.ThrowIfCancellationRequested();
                if (SqliteFileConnection.IsOffered(file.Path, _refusedTables))
                {
                    names.Add(file.Name);
                }
            }
            return names;
        }

        internal IReadOnlyCollection<string> RefusedTables => _refusedTables;

        // The one way from a name to an open file: with every lock and check of SqliteFileConnection.
        internal SqliteConnection Open(string name) => Open(name, write: false, out _);

        // The same, for SqliteWork. readWithoutLock: see SqliteFileConnection. write: only where Sqlite:AllowWrites is on.
        internal SqliteConnection Open(string name, bool write, out SqliteFileState? readWithoutLock)
        {
            var path = (Find(name) ?? throw NotFound(name)).Path;
            return !write ? SqliteFileConnection.Open(path, _refusedTables, _allowWrites, out readWithoutLock)
                : _allowWrites ? SqliteFileConnection.OpenToWrite(path, _refusedTables, out readWithoutLock)
                : throw new InvalidOperationException("Sqlite:AllowWrites is off.");
        }

        // Whether the app's system user may write the file too. Nothing is written. An error is for the next one who opens it.
        internal bool CanWrite(string name)
        {
            try
            {
                using var connection = Open(name, write: true, out _);
                return raw.sqlite3_db_readonly(connection.Handle, SqliteSchemaReader.MainSchema) == 0;
            }
            catch (SqliteException)
            {
                return true;
            }
        }

        internal static DatabaseObjectNotFoundException NotFound(string name)
            => new($"There is no database \"{name}\" in the server's folder for SQLite files.");

        // Null when the folder has no such file. The comparison is exact, also on Windows: a name comes from the list, and nothing
        // but a name in the list may match (no "..", no other case, no "name.db:stream", no trailing dot).
        private SqliteFile? Find(string name) => Files().Find(file => string.Equals(file.Name, name, StringComparison.Ordinal));

        // For the connect test: SqliteFolderException when the folder can't be listed. An empty one is fine.
        internal void EnsureReadable() => Files();

        // The files that may be databases, by name. A link isn't followed, wherever it leads: the folder is all that the administrator
        // shared. An empty file isn't a database yet; pipes and devices have no length either, and opening one could wait forever.
        // Nothing here opens a file: see SqliteFileConnection.
        private List<SqliteFile> Files()
        {
            try
            {
                return new DirectoryInfo(_path).EnumerateFiles()
                    .Where(file => file.Name.Length <= NameMaxLength
                        && Extensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase)
                        && file.LinkTarget is null
                        && file is { Exists: true, Length: > 0 })
                    .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase).ThenBy(file => file.Name, StringComparer.Ordinal)
                    .Select(file => new SqliteFile(file.Name, file.FullName))
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The message of the exception names the path, which is the administrator's to know: only the log gets the reason.
                _logger.LogWarning("The SQLite folder can't be read: {Error}", ex.GetType().Name);
                throw new SqliteFolderException();
            }
        }
    }
}
