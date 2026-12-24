using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using System.Runtime.InteropServices;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // A temporary folder with SQLite files, written with a connection of the driver's own, without the provider's locks.
    internal sealed class SqliteTestFiles : IDisposable
    {
        // As the API's AppDb.TellingTables.
        public static readonly string[] AppTables = ["data_protection_keys", "saved_connections"];
        public const string AppSchema = "create table data_protection_keys(xml); create table saved_connections(name); insert into data_protection_keys values('secret');";

        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("mdbnav-sqlite-unit-");

        public string Folder => _folder.FullName;
        public string this[string name] => Path.Combine(Folder, name);
        public string[] Names => _folder.EnumerateFileSystemInfos().Select(file => file.Name).Order(StringComparer.Ordinal).ToArray();

        public SqliteFolder Open(string? folder = null, bool allowWrites = false) => new(folder ?? Folder, AppTables, NullLogger<SqliteFolder>.Instance, allowWrites);

        public static SqliteConnection Connect(string path)
        {
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString);
            connection.Open();
            return connection;
        }

        // The first value that the statements return. Goes through every result and row: ExecuteScalar would swallow the error
        // of a later statement, and a setup that half ran would go unnoticed.
        public static object? Run(SqliteConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            object? first = null;
            do
            {
                while (reader.Read())
                {
                    first ??= reader.GetValue(0);
                }
            }
            while (reader.NextResult());
            return first;
        }

        public void Create(string name, string sql)
        {
            using var connection = Connect(this[name]);
            Run(connection, sql);
        }

        // Copies a file with whatever SQLite keeps next to it, as a program leaves them that is stopped in the middle.
        public void Copy(string name, string newName, params string[] endings)
        {
            foreach (var ending in endings)
            {
                File.Copy(this[name] + ending, this[newName] + ending);
            }
        }

        // False where the system refuses links: Windows without its developer mode. The tests of links then end early; CI runs them on Linux.
        public static bool TryLink(string link, string target)
        {
            try
            {
                File.CreateSymbolicLink(link, target);
                return true;
            }
            catch (IOException) when (OperatingSystem.IsWindows())
            {
                return false;
            }
        }

        public static void HardLink(string link, string target)
        {
            Assert.True(OperatingSystem.IsWindows() ? CreateHardLinkW(link, target, 0) : HardLinkOnUnix(target, link) == 0);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLinkW(string link, string target, nint security);

        [DllImport("libc", EntryPoint = "link", SetLastError = true)]
        private static extern int HardLinkOnUnix([MarshalAs(UnmanagedType.LPUTF8Str)] string target, [MarshalAs(UnmanagedType.LPUTF8Str)] string link);

        public void Dispose() => _folder.Delete(recursive: true);
    }
}
