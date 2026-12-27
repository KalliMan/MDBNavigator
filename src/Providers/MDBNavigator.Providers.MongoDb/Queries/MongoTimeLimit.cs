namespace MDBNavigator.Providers.MongoDb
{
    // How long the server may work on the next call of a command: maxTimeMS. Four things limit it: the command's own maxTimeMS, the
    // server owner's limit for a statement (QueryExecution:CommandTimeoutSeconds) and for the run (MaxRunSeconds), and for FerretDB one that
    // is always there. For FerretDB doesn't notice when its client goes away, and has no way to end what it does: PostgreSQL works on
    // under it. MongoDB does notice.
    // Only the time spent waiting for the server counts, not a slow browser's; the run's limit counts everything.
    internal sealed class MongoTimeLimit(bool isFerretDb, TimeProvider clock)
    {
        internal static readonly TimeSpan FerretDbDefault = TimeSpan.FromMinutes(10);

        // The app ends the run itself at its limit, with a message that says so. The server's own end comes a little later, for the call
        // that nobody could stop.
        private static readonly TimeSpan RunGrace = TimeSpan.FromSeconds(1);

        private enum Source { None, Command, Statement, Run, FerretDb }

        private long? _runStart;
        private TimeSpan _runLeft;
        private TimeSpan? _command;
        private TimeSpan? _statement;
        private TimeSpan _spent;
        private Source _source;

        internal void StartRun(TimeSpan timeLeft) => (_runStart, _runLeft) = (clock.GetTimestamp(), timeLeft + RunGrace);

        // maxTimeMs: the command's own. commandTimeoutSeconds: null or 0 is no limit.
        internal void StartStatement(int? maxTimeMs, int? commandTimeoutSeconds)
        {
            _command = maxTimeMs is { } own ? TimeSpan.FromMilliseconds(own) : null;
            _statement = commandTimeoutSeconds is > 0 and var seconds ? TimeSpan.FromSeconds(seconds) : null;
            _spent = TimeSpan.Zero;
        }

        // Counts a call to the server.
        internal async Task<T> Measure<T>(Func<Task<T>> call)
        {
            var start = clock.GetTimestamp();
            try
            {
                return await call();
            }
            finally
            {
                _spent += clock.GetElapsedTime(start);
            }
        }

        // For the next call; null when nothing limits it. At least 1: 0 would be "no limit" to the server.
        internal int? Next()
        {
            (var limit, _source) = Shortest();
            return limit is { } left ? (int)Math.Clamp(Math.Ceiling(left.TotalMilliseconds), 1, int.MaxValue) : null;
        }

        // How long the app itself waits for the next answer: a server that ends its work in time has sent it by then. Null when nothing
        // limits the command, for MongoDB may work on it for hours. A server that is gone is noticed all the same: the driver asks it for a
        // sign of life every 30 seconds, and ends its commands when none comes within five.
        internal TimeSpan? Patience() => Shortest().Limit is { } left ? (left > TimeSpan.Zero ? left : TimeSpan.Zero) + MongoPatience.Answer : null;

        private (TimeSpan? Limit, Source Source) Shortest()
        {
            TimeSpan? limit = null;
            var shortest = Source.None;
            Consider(_command - _spent, Source.Command);
            Consider(_statement - _spent, Source.Statement);
            Consider(_runStart is { } start ? _runLeft - clock.GetElapsedTime(start) : null, Source.Run);
            if (limit is null && isFerretDb)
            {
                Consider(FerretDbDefault - _spent, Source.FerretDb);
            }
            return (limit, shortest);

            void Consider(TimeSpan? candidate, Source source)
            {
                if (candidate is { } time && (limit is null || time < limit))
                {
                    (limit, shortest) = (time, source);
                }
            }
        }

        // What ran out, for the user, when the server ended the last call. Its own maxTimeMS has no code: it is the user's wish, and not a
        // limit of this server that the public demo counts against a guest.
        internal MongoDatabaseException Explain(MongoDatabaseException error) => _source switch
        {
            Source.Command => new MongoDatabaseException(FormattableString.Invariant($"Stopped after {_command!.Value.TotalMilliseconds:N0} ms, the maxTimeMS of this command.")),
            Source.Statement => new MongoDatabaseException(FormattableString.Invariant($"Stopped after {_statement!.Value.TotalSeconds:N0} seconds, this server's time limit for one command."),
                error.Code, error.CodeName),
            Source.FerretDb => new MongoDatabaseException(FormattableString.Invariant(
                $"Stopped after {FerretDbDefault.TotalMinutes:N0} minutes. FerretDB can't be stopped otherwise, so there is always a limit; maxTimeMS sets another one."), error.Code, error.CodeName),
            _ => error
        };
    }
}
