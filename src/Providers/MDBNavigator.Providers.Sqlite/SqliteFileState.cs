namespace MDBNavigator.Providers.Sqlite
{
    // How a file looked before it was opened with immutable=1. Asked from the folder, never by opening the file (SqliteFileConnection
    // says why). In WAL mode another program's changes go into the -wal file first and don't touch what this app reads; only when they are
    // moved into the file itself does a reader without locks see a mixture, and then the time of its last change is a new one.
    internal sealed record SqliteFileState(string Path, long Length, DateTime LastWrite)
    {
        public static SqliteFileState Of(string path)
        {
            var file = new FileInfo(path);
            return file.Exists ? new(path, file.Length, file.LastWriteTimeUtc) : new(path, -1, default);
        }

        public bool HasChanged => Of(Path) != this;
    }
}
