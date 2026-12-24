using FluentValidation;
using MDBNavigator.API.Errors;
using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.Workbench.Application.Assistant;
using MDBNavigator.Workbench.Application.CsvImport;
using Microsoft.Data.Sqlite;
using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Middleware
{
    public class ExceptionMiddleware
    {
        // For an error of the app's own database. It says whose database it was: in this app "a database error" is the user's server.
        private const string OwnDatabaseMessage = "The app could not use its own database. Please try again later.";

        private readonly RequestDelegate _next;
        private readonly ILogger<ExceptionMiddleware> _logger;
        private readonly IHostEnvironment _env;

        public ExceptionMiddleware(RequestDelegate next,
            ILogger<ExceptionMiddleware> logger,
            IHostEnvironment env)
        {
            _next = next;
            _logger = logger;
            _env = env;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            try
            {
                await _next(context);
            }
            catch (Exception ex) when (context.RequestAborted.IsCancellationRequested && IsCancellation(context, ex))
            {
                // The client went away (tab closed, request aborted) and its CancellationToken stopped the work: an
                // OperationCanceledException, or the driver's own error for a cancelled command. Nobody is left to
                // receive a response, so this is not an error.
                _logger.LogDebug("Request {Method} {Path} was aborted by the client", context.Request.Method, context.Request.Path);
            }
            catch (Exception ex)
            {
                var (statusCode, message) = MapException(ex, context.RequestServices.GetService<IDatabaseErrorDescriber>());

                // The app's own database: with SQLite's number, which says what it was (5: locked, 11: damaged, 13: the disk is full).
                // Its words stay out of the log, as those of every database's error do (LoggedError), and out of the answer.
                if (IsOwnDatabaseError(ex))
                {
                    _logger.LogError("The app's own database failed for {Method} {Path} with SQLite error {Number}: {Error}",
                        context.Request.Method, context.Request.Path, ((SqliteException)ex).SqliteExtendedErrorCode, LoggedError.Details(ex));
                }
                // A provider being down is no bug of ours: a warning, like the 4xx answers.
                else if (statusCode >= 500 && ex is not AssistantUnavailableException)
                {
                    _logger.LogError("Unhandled exception for {Method} {Path}: {Error}", context.Request.Method, context.Request.Path, LoggedError.Details(ex));
                }
                else
                {
                    _logger.LogWarning("Request {Method} {Path} failed with {StatusCode}: {Error}",
                        context.Request.Method, context.Request.Path, statusCode, LoggedError.Summary(ex));
                }

                // Part of the response is already sent: it can't be replaced by an error body.
                if (context.Response.HasStarted)
                {
                    throw;
                }

                context.Response.ContentType = "application/json";
                context.Response.StatusCode = statusCode;
                if (ex is TooManyRequestsException { RetryAfter: { } retryAfter })
                {
                    context.Response.Headers.RetryAfter =
                        Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                var response = _env.IsDevelopment()
                    ? new ErrorResponse(statusCode, message, ex.StackTrace?.ToString() ?? string.Empty)
                    : new ErrorResponse(statusCode, message);

                // Lets the browser tell an expired connection from any other error without reading the message.
                if (ex is NotConnectedException notConnected)
                {
                    response.Code = NotConnectedException.Code;
                    response.ConnectionId = notConnected.ConnectionId;
                }

                var options = new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                };

                var json = JsonSerializer.Serialize(response, options);
                await context.Response.WriteAsync(json);
            }
        }

        // The providers' describers know their drivers' cancel errors (IDatabaseErrorDescriber.IsCancellation).
        private static bool IsCancellation(HttpContext context, Exception ex)
            => ex is OperationCanceledException
                || context.RequestServices.GetService<IDatabaseErrorDescriber>()?.IsCancellation(ex) == true;

        // The app's own database (accounts, saved connections, saved queries) is a SQLite file, and what goes wrong with it comes as the
        // driver's own SqliteException. An error with a user's SQLite file is never that type itself: the provider throws its own, which
        // derives from it (SqliteFileException) or from DbException.
        private static bool IsOwnDatabaseError(Exception ex) => ex.GetType() == typeof(SqliteException);

        // Errors caused by the request or the user's database (bad input, failed connection, SQL error) are 4xx
        // with their message; anything else is a bug: 500, with details only in Development.
        private (int StatusCode, string Message) MapException(Exception ex, IDatabaseErrorDescriber? errorDescriber) => ex switch
        {
            ObjectNotFoundException or DatabaseObjectNotFoundException => ((int)HttpStatusCode.NotFound, ex.Message),
            ConflictException => ((int)HttpStatusCode.Conflict, ex.Message),
            TooManyRequestsException => ((int)HttpStatusCode.TooManyRequests, ex.Message),
            CaptchaRequiredException => ((int)HttpStatusCode.PreconditionRequired, ex.Message),
            AssistantUnavailableException => ((int)HttpStatusCode.ServiceUnavailable, ex.Message),
            // Before DbException, which it is too. Not the request's doing, so no 400, and SQLite's words name the app's tables and
            // columns: the user gets a plain sentence. Development shows them, as for every 500.
            _ when IsOwnDatabaseError(ex) => ((int)HttpStatusCode.InternalServerError, _env.IsDevelopment() ? ex.Message : OwnDatabaseMessage),
            // The user's database: the server's own message says what is wrong with the SQL or the connection.
            DbException => ((int)HttpStatusCode.BadRequest, errorDescriber?.Describe(ex) ?? ex.Message),
            ValidationException
                or InvalidScriptException
                or NotConnectedException
                or ConnectionFailedException
                or ConnectionNotAllowedException
                // A certificate the connection's server type refused: at connect, or later on an open connection (one that
                // expired meanwhile).
                or ServerCertificateException
                // NotSupportedException: a server type without a provider, or a feature the connection's server type doesn't
                // have (FeatureNotAvailableException).
                or NotSupportedException
                or ArgumentException => ((int)HttpStatusCode.BadRequest, ex.Message),
            // The value from the file is for the answer, not for the log above.
            CsvFormatException csv => ((int)HttpStatusCode.BadRequest, csv.MessageWithValue),
            // The request body was refused by Kestrel (too large, or cut off): its own status. The text for 413 is ours,
            // because Import CSV is the only place a body can be that big.
            BadHttpRequestException bad => (bad.StatusCode, bad.StatusCode == StatusCodes.Status413PayloadTooLarge
                ? "The upload is larger than allowed: a CSV file can have at most 100 MB."
                : ex.Message),
            _ => ((int)HttpStatusCode.InternalServerError,
                _env.IsDevelopment() ? ex.Message : "An unexpected error occurred.")
        };
    }
}
