using Gatehouse.Accounts;
using MDBNavigator.SharedKernel.Captcha;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests.Infrastructure
{
    [CollectionDefinition(Name)]
    public sealed class DemoContactCollection : ICollectionFixture<DemoContactAppFixture>
    {
        public const string Name = "API with the demo contact form";
    }

    // The demo with a small daily total for the contact form, so the tests are short, and with what its tests need to
    // change: the email delivery can fail, the CAPTCHA can be switched on, and everything the app logs is kept. An app of
    // its own: the moved clock and the used-up daily total would change what the other demo tests see.
    public class DemoContactAppFixture : DemoAppFixture
    {
        public const int ContactMessagesPerDay = 5;
        public const string GoodCaptchaToken = "good-captcha-token";

        public SwitchableDelivery Delivery { get; private set; } = null!;
        public SwitchableCaptcha Captcha { get; } = new();
        public CapturedLogs Logs { get; } = new();

        protected override IReadOnlyDictionary<string, string> AppSettings() => new Dictionary<string, string>(base.AppSettings())
        {
            ["Demo:ContactMessagesPerDay"] = ContactMessagesPerDay.ToString(),
            // The tests come from one address: this limit has an app of its own (DemoContactLimitAppFixture).
            ["Demo:ContactMessagesPerIpPerHour"] = "10000",
        };

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            Delivery = new SwitchableDelivery(Emails);
            services.AddSingleton<IEmailDelivery>(Delivery);
            services.AddSingleton<ICaptchaVerifier>(Captcha);
            services.AddSingleton<ILoggerProvider>(Logs);
        }

        public async Task<HttpResponseMessage> ContactAsync(object body, string? captchaToken = null)
        {
            using var client = CreateAnonymousClient();
            if (captchaToken is not null)
            {
                client.DefaultRequestHeaders.Add("Captcha-Token", captchaToken);
            }
            return await client.PostAsJsonAsync("/api/demo/contact", body);
        }

        public Task<HttpResponseMessage> ContactAsync(string name, string email, string message, string? captchaToken = null)
            => ContactAsync(new { name, email, message }, captchaToken);
    }

    // The same app with the contact form's hourly limit for one address set low (the other fixture's tests come from
    // one address, so they can't use it).
    public sealed class DemoContactLimitAppFixture : DemoContactAppFixture
    {
        public const int ContactMessagesPerIpPerHour = 3;

        protected override IReadOnlyDictionary<string, string> AppSettings() => new Dictionary<string, string>(base.AppSettings())
        {
            ["Demo:ContactMessagesPerIpPerHour"] = ContactMessagesPerIpPerHour.ToString(),
            ["Demo:ContactMessagesPerDay"] = "1000",
        };
    }

    [CollectionDefinition(Name)]
    public sealed class DemoContactLimitCollection : ICollectionFixture<DemoContactLimitAppFixture>
    {
        public const string Name = "API with the demo contact form's address limit";
    }

    // Passes emails on to the catcher, or fails like an SMTP server that refuses: the exception's text holds the
    // recipient's address, as a real one's often does, so a test can see that it doesn't reach the log.
    public sealed class SwitchableDelivery(CapturedEmails inner) : IEmailDelivery
    {
        public const string RefusalText = "550 5.1.1 refused <owner@example.test> by smtp.invalid";

        public volatile bool Fail;

        public Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Fail ? throw new InvalidOperationException(RefusalText) : inner.SendAsync(message, ct);
        }
    }

    // Enabled only while a test switches it on; then only GoodCaptchaToken passes, as a token that was solved.
    public sealed class SwitchableCaptcha : ICaptchaVerifier
    {
        public volatile bool On;

        public bool Enabled => On;

        public Task<bool> VerifyAsync(string? token, CancellationToken ct = default)
            => Task.FromResult(token == DemoContactAppFixture.GoodCaptchaToken);
    }

    // Everything the app logs, as text.
    public sealed class CapturedLogs : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public string Text => string.Join('\n', _lines);

        public ILogger CreateLogger(string categoryName) => new CapturedLogger(categoryName, _lines);

        public void Dispose()
        {
        }

        private sealed class CapturedLogger(string category, ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => lines.Enqueue($"{logLevel} {category}: {formatter(state, exception)} {exception}");
        }
    }
}
