using MDBNavigator.API.Errors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using System.Collections.Concurrent;

namespace MDBNavigator.API.Filters
{
    // For actions that change a database. When a connection drops before any of the answer has arrived, a browser may send
    // the same POST again by itself, and neither the user nor our JavaScript is told: an added row would be added twice.
    // So the UI gives every POST a key of its own, and a request whose key was here before isn't run: it gets the answer
    // of the first one, and waits for it when that is still running.
    //
    // The rate limiter comes before this: a repeated request that is just over the limit gets a 429 and not the first
    // answer. That takes a dropped connection on the last request a minute allows, so it is accepted.
    //
    // A request without the header runs as ever, so other clients need not know about it.
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class RunOnceAttribute() : ServiceFilterAttribute(typeof(RunOnceFilter));

    // One for the whole app: it holds the answers. They are in memory only, and the second request of a browser comes at
    // once, so a short time is enough.
    public sealed class RunOnceFilter : IAsyncActionFilter
    {
        public const string HeaderName = "Idempotency-Key";
        public const int KeyMaxLength = 100;
        public const string UnknownMessage = "The connection broke while this was running, so it isn't known whether it was done. Check before you do it again.";
        public static readonly TimeSpan KeepAnswersFor = TimeSpan.FromMinutes(2);

        // How the first request ended: one of the two, or neither when its client was gone before it ended.
        private sealed record Answer(IActionResult? Result, Exception? Exception);

        private sealed class Run
        {
            public TaskCompletionSource<Answer> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            // UTC ticks; a run without an answer yet never expires.
            public long ExpiresAtTicks = long.MaxValue;
        }

        private readonly ConcurrentDictionary<(string SessionId, string Path, string Key), Run> _runs = new();
        private readonly TimeProvider _time;

        public RunOnceFilter(TimeProvider time)
        {
            _time = time;
        }

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var http = context.HttpContext;
            var header = http.Request.Headers[HeaderName];
            if (header.Count == 0)
            {
                await next();
                return;
            }
            if (header.Count != 1 || string.IsNullOrWhiteSpace(header[0]) || header[0]!.Length > KeyMaxLength)
            {
                context.Result = new BadRequestObjectResult(new ErrorResponse(StatusCodes.Status400BadRequest,
                    $"The '{HeaderName}' header must have one value of at most {KeyMaxLength} characters."));
                return;
            }

            RemoveExpired();
            // Per session, so nobody can reach another user's answer. RequireSessionIdAttribute has set it.
            var sessionId = (string)http.Items[RequireSessionIdAttribute.ItemKey]!;
            var run = new Run();
            var first = _runs.GetOrAdd((sessionId, http.Request.Path.ToString(), header[0]!), run);
            if (first != run)
            {
                await AnswerAgainAsync(context, first);
                return;
            }

            var answer = new Answer(null, null);
            try
            {
                var executed = await next();
                // An error after the client went away is mostly the work being stopped, and it may have been done all the same.
                if (executed.Exception is null || !http.RequestAborted.IsCancellationRequested)
                {
                    answer = new Answer(executed.Result, executed.Exception);
                }
            }
            finally
            {
                Volatile.Write(ref run.ExpiresAtTicks, (_time.GetUtcNow() + KeepAnswersFor).UtcTicks);
                run.Answer.SetResult(answer);
            }
        }

        private static async Task AnswerAgainAsync(ActionExecutingContext context, Run first)
        {
            var answer = await first.Answer.Task.WaitAsync(context.HttpContext.RequestAborted);
            if (answer.Exception is not null)
            {
                // ExceptionMiddleware makes the same error answer of it as for the first request. Wrapped it wouldn't
                // recognize it; thrown again as it is, only the stack trace grows.
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(answer.Exception);
            }

            context.Result = answer.Result switch
            {
                // A result object belongs to the request that executes it, so this one gets its own.
                ObjectResult result => new ObjectResult(result.Value) { StatusCode = result.StatusCode },
                { } result => result,
                // A 5xx, because that is what the UI takes as "may have been done".
                null => new ObjectResult(new ErrorResponse(StatusCodes.Status503ServiceUnavailable, UnknownMessage))
                { StatusCode = StatusCodes.Status503ServiceUnavailable }
            };
        }

        private void RemoveExpired()
        {
            var now = _time.GetUtcNow().UtcTicks;
            foreach (var (key, run) in _runs)
            {
                if (Volatile.Read(ref run.ExpiresAtTicks) <= now)
                {
                    _runs.TryRemove(key, out _);
                }
            }
        }
    }
}
