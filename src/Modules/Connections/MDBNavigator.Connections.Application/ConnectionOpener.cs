using MDBNavigator.Providers.Abstractions;
using MDBNavigator.SharedKernel;
using MDBNavigator.SharedKernel.Captcha;
using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.SharedKernel.Violations;

namespace MDBNavigator.Connections.Application
{
    // Connect and reconnect both come here, so both count towards the failed-connect wait. Every failure counts
    // (wrong password, unreachable host, refused by the connection guard): each one tells a prober something.
    public class ConnectionOpener
    {
        private readonly IConnectionCache _cache;
        private readonly DatabaseConnector _connector;
        private readonly IConnectAttemptLimiter _limiter;
        private readonly ICaptchaVerifier _captcha;
        private readonly IConnectionAccess _access;
        // Only in the public demo, which counts refused actions against a guest.
        private readonly IViolationRecorder? _violations;

        public ConnectionOpener(IConnectionCache cache, DatabaseConnector connector, IConnectAttemptLimiter limiter, ICaptchaVerifier captcha,
            IConnectionAccess access, IViolationRecorder? violations = null)
        {
            _cache = cache;
            _connector = connector;
            _limiter = limiter;
            _captcha = captcha;
            _access = access;
            _violations = violations;
        }

        // The provider's message says why (e.g. "password authentication failed for user ..."). Network errors
        // are wrapped ("Failed to connect to host:port") with the actual cause ("connection refused") inside. A refused
        // certificate says it all itself (its inner exception only marks it for the log).
        public static string DescribeConnectionError(Exception ex)
            => ex is ServerCertificateException ? ex.Message
                : ex.InnerException is { Message.Length: > 0 } inner && !ex.Message.Contains(inner.Message)
                ? $"{ex.Message} ({inner.Message})"
                : ex.Message;

        public async Task<ConnectedResultDto> ConnectAsync(
            string sessionId,
            string connectionId,
            ConnectionSettings settings,
            string? captchaToken,
            CancellationToken ct = default)
        {
            var userId = SessionKey.UserIdOf(sessionId);
            if (_limiter.GetWait(userId) is { } wait)
            {
                await RequireCaptchaOrWaitAsync(userId, captchaToken, wait, ct);
            }

            // Kept with the connection: the runs, and everything else that uses it, happen without the request that opened it.
            settings = settings with { IsReadOnly = settings.IsReadOnly || _access.MayOnlyRead };

            // Declared here, because the opened client lives only inside the try.
            string? openDatabaseName;
            try
            {
                await using var database = await _connector.OpenAsync(settings, ct: ct);
                openDatabaseName = database.OpenDatabaseName;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // Not when the client went away: that says nothing about the host or the password.
                _limiter.RecordFailure(userId);
                await RecordAsync(userId, ViolationKind.ConnectionRefused);
                throw;
            }
            _cache.Set(sessionId, connectionId, settings);

            var usesNetwork = ServerTypes.UsesNetwork(settings.ServerType);
            var encryption = settings.EffectiveEncryption;
            return new ConnectedResultDto
            {
                ConnectionId = connectionId,
                ConnectionName = usesNetwork ? $"{settings.ServerName}:{settings.Port}" : ServerTypes.NameOf(settings.ServerType),
                ServerName = settings.ServerName,
                Port = settings.Port,
                ServerType = ServerTypes.NameOf(settings.ServerType),
                UserName = settings.UserName,
                DatabaseName = settings.DatabaseName,
                OpenDatabaseName = openDatabaseName,
                Features = DatabaseFeatures.NamesOf(_connector.ProviderFor(settings.ServerType).Features),
                Encryption = usesNetwork ? EncryptionModes.NameOf(encryption.Mode) : null,
                TrustServerCertificate = encryption.TrustServerCertificate,
                HostNameInCertificate = encryption.HostNameInCertificate
            };
        }

        // With a CAPTCHA configured, it replaces the wait: every connect needs a newly solved one until the wait is over,
        // so each further guess costs a person's attention (Turnstile) or seconds of computing (ALTCHA). A successful
        // connect doesn't end the wait early, for the same reason it doesn't reset the failure count.
        private async Task RequireCaptchaOrWaitAsync(string userId, string? token, TimeSpan wait, CancellationToken ct)
        {
            // Asking again while the wait lasts is itself refused, and counted.
            if (!_captcha.Enabled)
            {
                await RecordAsync(userId, ViolationKind.LimitReached);
                var minutes = (int)Math.Ceiling(wait.TotalMinutes);
                throw new TooManyRequestsException(
                    $"Too many failed connection attempts. Please try again in {minutes} minute{(minutes == 1 ? "" : "s")}.", wait);
            }

            if (string.IsNullOrEmpty(token))
            {
                await RecordAsync(userId, ViolationKind.LimitReached);
                throw new CaptchaRequiredException("Too many failed connection attempts. Please complete the CAPTCHA to try again.");
            }
            if (!await _captcha.VerifyAsync(token, ct))
            {
                await RecordAsync(userId, ViolationKind.LimitReached);
                throw new CaptchaRequiredException("The CAPTCHA check didn't pass. Please try it again.");
            }
        }

        private Task RecordAsync(string userId, ViolationKind kind)
            => _violations is null ? Task.CompletedTask : _violations.RecordAsync(userId, kind);
    }
}
