using Gatehouse.Accounts;
using MDBNavigator.Accounts.Email;
using Microsoft.Extensions.Logging;

namespace MDBNavigator.Accounts.Demo
{
    public enum DemoContactOutcome { Sent, DailyLimit, Failed }

    // The demo's contact form: a visitor's message goes to the owner (Demo:OwnerEmail) as an email and is forgotten.
    // Nothing is stored, and neither the name, the address nor the message is logged.
    //
    // Only Demo:ContactMessagesPerDay messages go out per UTC day, from everybody: the sign-in links use the same mail
    // account, and its daily quota must not run out because of the form. The count is in memory, per server instance, like
    // the demo's other limits; a restart begins a new count.
    public sealed class DemoContact
    {
        // In sync with DEMO_CONTACT_MESSAGE_MAX_LENGTH in the UI (demoContactLimits.ts).
        public const int MessageMaxLength = 4000;

        private readonly IEmailDelivery _delivery;
        private readonly DemoOptions _options;
        private readonly TimeProvider _time;
        private readonly ILogger<DemoContact> _logger;

        private readonly Lock _sync = new();
        private DateOnly _day;
        private int _taken;

        public DemoContact(IEmailDelivery delivery, DemoOptions options, TimeProvider time, ILogger<DemoContact> logger)
        {
            _delivery = delivery;
            _options = options;
            _time = time;
            _logger = logger;
        }

        // Sends before it returns (unlike the sign-in links), so the visitor learns when it failed.
        // When the visitor closes the page (ct), the exception goes on.
        public async Task<DemoContactOutcome> SendAsync(string name, string email, string message, CancellationToken ct)
        {
            if (TakePlace() is not { } day)
            {
                return DemoContactOutcome.DailyLimit;
            }

            try
            {
                await _delivery.SendAsync(EmailTemplates.DemoMessage(_options.OwnerEmail, name, email, message), ct);
                return DemoContactOutcome.Sent;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                GiveBack(day);
                throw;
            }
            catch (Exception ex)
            {
                GiveBack(day);
                // The type only: an SMTP server's answer in the exception often holds the recipient's address.
                _logger.LogError("Sending the demo contact email failed ({ExceptionType})", ex.GetType().Name);
                return DemoContactOutcome.Failed;
            }
        }

        // The day the place belongs to, or null when the day's messages are used up.
        private DateOnly? TakePlace()
        {
            lock (_sync)
            {
                var today = Today();
                if (_day != today)
                {
                    _day = today;
                    _taken = 0;
                }
                if (_taken >= _options.ContactMessagesPerDay)
                {
                    return null;
                }
                _taken++;
                return today;
            }
        }

        // A message that wasn't sent doesn't use up the day's quota. Not after midnight: that place belonged to the old day.
        private void GiveBack(DateOnly day)
        {
            lock (_sync)
            {
                if (_day == day && _taken > 0)
                {
                    _taken--;
                }
            }
        }

        private DateOnly Today() => DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
    }
}
