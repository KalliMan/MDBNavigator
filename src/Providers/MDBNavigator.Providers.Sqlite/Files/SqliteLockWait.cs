using SQLitePCL;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MDBNavigator.Providers.Sqlite
{
    // How long one connection waits for others that have locked its file: a time for all its calls together, until Refill. SQLite's own setting
    // (busy_timeout) counts anew for each call. A full-text or geometry table runs many statements of its own inside the user's one, and so does a
    // trigger; when they outgrow SQLite's cache while another program reads the file, each tries to write into it and would wait the whole time:
    // an INSERT of 60,000 rows into a full-text table was still running after 40 seconds. Without a wait such a call fails at once, and SQLite
    // keeps the changes in memory.
    // Stop ends the wait. With SQLite's own setting nothing does.
    // Only for the thread of a SqliteWork. Setting a busy_timeout on the connection would take this handler off again: the PRAGMA is refused
    // (SqliteFileConnection), and the driver never sets one.
    internal sealed class SqliteLockWait : IDisposable
    {
        private const string Library = "e_sqlite3";

        // Windows makes about 16 of it.
        private const int MsBetweenTries = 10;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int BusyHandler(nint wait, int tries);

        // Kept in a static field: SQLite calls it for as long as a connection lives, and the garbage collector must not take it.
        // It must not throw: SQLite calls it from native code.
        private static readonly BusyHandler TryAgain = (wait, _) => ((SqliteLockWait)GCHandle.FromIntPtr(wait).Target!).Wait() ? 1 : 0;

        // SQLitePCLRaw doesn't offer the call, so it is made here, in the library that SQLitePCLRaw has loaded already.
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int sqlite3_busy_handler(nint database, BusyHandler? handler, nint wait);

        private readonly sqlite3 _database;
        private readonly TimeSpan _usual;
        private readonly CancellationToken _stopping;
        // What SQLite gives back at each call. Valid until Dispose, which takes the handler off first.
        private GCHandle _self;

        internal SqliteLockWait(sqlite3 database, TimeSpan usual, CancellationToken stopping)
        {
            // Another library would get a connection that it didn't make.
            if (raw.GetNativeLibraryName() != Library)
            {
                throw new InvalidOperationException($"SQLite is expected in the library {Library}, not in {raw.GetNativeLibraryName()}.");
            }
            _database = database;
            _usual = Left = usual;
            _stopping = stopping;
            _self = GCHandle.Alloc(this);
            // Its only answer is "all right".
            sqlite3_busy_handler(database.DangerousGetHandle(), TryAgain, GCHandle.ToIntPtr(_self));
        }

        // Zero or less: a locked file is an error at once.
        internal TimeSpan Left { get; set; }

        internal void Refill() => Left = _usual;

        // False: SQLite gives up, with "database is locked" where the call needs the lock.
        private bool Wait()
        {
            if (Left <= TimeSpan.Zero || _stopping.IsCancellationRequested)
            {
                return false;
            }
            // The time it really took, which on a busy server is much more than was asked for.
            var before = Stopwatch.GetTimestamp();
            Thread.Sleep(MsBetweenTries);
            Left -= Stopwatch.GetElapsedTime(before);
            return true;
        }

        // Before the connection is closed.
        public void Dispose()
        {
            if (_self.IsAllocated)
            {
                sqlite3_busy_handler(_database.DangerousGetHandle(), null, 0);
                _self.Free();
            }
        }
    }
}
