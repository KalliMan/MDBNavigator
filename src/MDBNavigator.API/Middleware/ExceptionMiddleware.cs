using FluentValidation;
using MDBNavigator.API.Errors;
using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.Workbench.Application.Assistant;
using MDBNavigator.Workbench.Application.CsvImport;
using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Middleware
{
    public class ExceptionMiddleware
    {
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
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // The client went away (tab closed, request aborted) and its CancellationToken stopped the work.
                // Nobody is left to receive a response, so this is not an error.
                _logger.LogDebug("Request {Method} {Path} was aborted by the client", context.Request.Method, context.Request.Path);
            }
            catch (Exception ex)
            {
                var (statusCode, message) = MapException(ex, context.RequestServices.GetService<IDatabaseErrorDescriber>());

                // A provider being down is no bug of ours: a warning, like the 4xx answers.
                if (statusCode >= 500 && ex is not AssistantUnavailableException)
                {
                    _logger.LogError(ex, "Unhandled exception for {Method} {Path}", context.Request.Method, context.Request.Path);
                }
                else
                {
                    _logger.LogWarning("Request {Method} {Path} failed with {StatusCode}: {Message}",
                        context.Request.Method, context.Request.Path, statusCode, ex.Message);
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

        // Errors caused by the request or the database (bad input, failed connection, SQL error) are 4xx
        // with their message; anything else is a bug: 500, with details only in Development.
        private (int StatusCode, string Message) MapException(Exception ex, IDatabaseErrorDescriber? errorDescriber) => ex switch
        {
            ObjectNotFoundException or DatabaseObjectNotFoundException => ((int)HttpStatusCode.NotFound, ex.Message),
            ConflictException => ((int)HttpStatusCode.Conflict, ex.Message),
            TooManyRequestsException => ((int)HttpStatusCode.TooManyRequests, ex.Message),
            CaptchaRequiredException => ((int)HttpStatusCode.PreconditionRequired, ex.Message),
            AssistantUnavailableException => ((int)HttpStatusCode.ServiceUnavailable, ex.Message),
            DbException => ((int)HttpStatusCode.BadRequest, errorDescriber?.Describe(ex) ?? ex.Message),
            ValidationException
                or InvalidScriptException
                or NotConnectedException
                or ConnectionFailedException
                or ConnectionNotAllowedException
                or NotSupportedException
                or CsvFormatException
                or ArgumentException => ((int)HttpStatusCode.BadRequest, ex.Message),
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
