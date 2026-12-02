using System.Security.Cryptography;
using System.Text.Json;
using His.Hope.IdentityService.Application.KnownDevices;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.ServiceDefaults;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Api.KnownDevices;

/// <summary>An e-mail waiting in the Redis-backed identity e-mail outbox.</summary>
public sealed record IdentityEmailMessage(
    string To, string Subject, string Body, string Kind, Guid UserId, DateTimeOffset EnqueuedAt, int Attempts = 0);

/// <summary>
/// Durable hand-off of security e-mails to <see cref="IdentityEmailOutboxWorker"/>, so the
/// request that triggers them never waits for (or fails because of) the mail provider.
/// New messages go in on the left, the worker takes the oldest from the right. The list is
/// bounded: beyond <see cref="MaxQueued"/> the oldest messages are dropped and counted
/// (identity_email_outbox_dropped_total{reason="outbox_full"}).
/// </summary>
public static class IdentityEmailOutbox
{
    public const string Key = "hishop:identity:email-outbox";
    public const int MaxQueued = 5000;

    public static Task EnqueueAsync(IDatabase redis, IdentityEmailMessage message) =>
        EnqueueAsync(redis, message, Key, MaxQueued);

    public static async Task EnqueueAsync(IDatabase redis, IdentityEmailMessage message, string key, int maxQueued)
    {
        var length = await redis.ListLeftPushAsync(key, JsonSerializer.Serialize(message));
        for (var excess = length - Math.Max(1, maxQueued); excess > 0; excess--)
        {
            if ((await redis.ListRightPopAsync(key)).HasValue)
                IdentityEmailMetrics.Dropped("outbox_full");
        }
    }
}

/// <summary>
/// Identity e-mail delivery metrics on the identity meter (His.Hope.Identity, already on the
/// OpenTelemetry allow-list): identity_email_provider_delivers (1 real provider, 0 noop or
/// disabled), identity_email_provider_ready (0 while the provider is configured but cannot
/// send, e.g. no token in Vault), identity_email_outbox_depth, and the counters
/// identity_email_sent_total and identity_email_outbox_dropped_total{reason}.
/// </summary>
public static class IdentityEmailMetrics
{
    private static readonly System.Diagnostics.Metrics.Meter Meter = new("His.Hope.Identity", "1.0.0");
    private static readonly System.Diagnostics.Metrics.Counter<long> SentCounter =
        Meter.CreateCounter<long>("identity_email_sent_total", description: "Identity e-mails accepted by the provider");
    private static readonly System.Diagnostics.Metrics.Counter<long> DroppedCounter =
        Meter.CreateCounter<long>("identity_email_outbox_dropped_total", description: "Identity e-mails dropped from the outbox, by reason");

    public static void Sent() => SentCounter.Add(1);

    public static void Dropped(string reason) =>
        DroppedCounter.Add(1, new KeyValuePair<string, object?>("reason", reason));

    internal static void RegisterGauges(IdentityEmailDeliveryStatus status)
    {
        Meter.CreateObservableGauge("identity_email_provider_delivers",
            () => status.DeliversMail ? 1 : 0,
            description: "1 when identity e-mail goes to a real provider, 0 when it is noop or disabled");
        Meter.CreateObservableGauge("identity_email_provider_ready",
            () => status.DeliversMail && !status.ProviderUnavailable ? 1 : 0,
            description: "1 when the e-mail provider is configured and its last send was not refused for configuration");
        Meter.CreateObservableGauge("identity_email_outbox_depth",
            () => status.QueueDepth,
            description: "Identity e-mails waiting in the Redis outbox");
    }
}

/// <summary>What the outbox worker last saw; read by the gauges and the identity-email health check.</summary>
public sealed class IdentityEmailDeliveryStatus
{
    private static int gaugesRegistered;

    public IdentityEmailDeliveryStatus(IOptionsMonitor<EmailProviderOptions> options)
    {
        Options = options;
        if (Interlocked.Exchange(ref gaugesRegistered, 1) == 0)
            IdentityEmailMetrics.RegisterGauges(this);
    }

    private IOptionsMonitor<EmailProviderOptions> Options { get; }

    public bool DeliversMail => Options.CurrentValue.DeliversMail;
    public string Provider => Options.CurrentValue.DeliversMail ? Options.CurrentValue.Provider : EmailProviderOptions.NoopProvider;
    public volatile bool ProviderUnavailable;
    public long QueueDepth => Interlocked.Read(ref queueDepth);
    private long queueDepth;

    public void SetQueueDepth(long depth) => Interlocked.Exchange(ref queueDepth, depth);
}

/// <summary>
/// "Notifications are not delivered" made visible: Degraded in Production while the e-mail
/// provider is noop/disabled, or while a configured provider cannot send (missing token).
/// Not tagged "ready", so it never takes the pod out of service.
/// </summary>
public sealed class IdentityEmailHealthCheck(IdentityEmailDeliveryStatus status, IHostEnvironment environment) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var data = new Dictionary<string, object>
        {
            ["provider"] = status.Provider,
            ["delivers"] = status.DeliversMail,
            ["providerReady"] = status.DeliversMail && !status.ProviderUnavailable,
            ["queued"] = status.QueueDepth
        };
        if (!status.DeliversMail)
            return Task.FromResult(environment.IsProduction()
                ? HealthCheckResult.Degraded("Identity e-mail provider is noop or disabled: security notifications are queued, not delivered.", data: data)
                : HealthCheckResult.Healthy("Identity e-mail provider is noop outside Production.", data));
        if (status.ProviderUnavailable)
            return Task.FromResult(HealthCheckResult.Degraded("Identity e-mail provider is configured but cannot send (token or account missing); mail is kept in the outbox.", data: data));
        return Task.FromResult(HealthCheckResult.Healthy("Identity e-mail provider is delivering.", data));
    }
}

public sealed record NotMeTokenPayload(Guid UserId, Guid KnownDeviceId, DateTimeOffset IssuedAt, string Nonce);

/// <summary>
/// The "Không phải tôi" link token: a DataProtection-protected, time-limited payload
/// {userId, knownDeviceId, issuedAt}. It is single-use through a Redis key on its nonce.
/// </summary>
public static class NotMeTokens
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);
    private const string Purpose = "HisHope.KnownDevice.NotMe.v1";

    public static string Create(IDataProtectionProvider provider, Guid userId, Guid deviceId)
    {
        var payload = new NotMeTokenPayload(userId, deviceId, DateTimeOffset.UtcNow,
            WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(16)));
        return Protector(provider).Protect(JsonSerializer.Serialize(payload), Lifetime);
    }

    public static NotMeTokenPayload? Read(IDataProtectionProvider provider, string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 2048)
            return null;
        try
        {
            var payload = JsonSerializer.Deserialize<NotMeTokenPayload>(Protector(provider).Unprotect(token));
            return payload is not null && DateTimeOffset.UtcNow - payload.IssuedAt <= Lifetime ? payload : null;
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    public static string UsedKey(NotMeTokenPayload payload) => $"hishop:known-device:not-me:used:{payload.Nonce}";

    public static Task<bool> IsUsedAsync(IDatabase redis, NotMeTokenPayload payload) =>
        redis.KeyExistsAsync(UsedKey(payload));

    /// <summary>Marks the token used; false when it had already been used.</summary>
    public static Task<bool> TryConsumeAsync(IDatabase redis, NotMeTokenPayload payload) =>
        redis.StringSetAsync(UsedKey(payload), "1", Lifetime + TimeSpan.FromDays(1), When.NotExists);

    private static ITimeLimitedDataProtector Protector(IDataProtectionProvider provider) =>
        provider.CreateProtector(Purpose).ToTimeLimitedDataProtector();
}

/// <summary>
/// Queues the "new sign-in" e-mail and mobile push for a sign-in from a device that was not
/// trusted before. Nothing is sent inline and a failure is logged, never thrown.
/// </summary>
public static class NewDeviceSignInNotifier
{
    /// <summary>One notice per device and month unless the device is new or was signed out.</summary>
    private static readonly TimeSpan RepeatSuppression = TimeSpan.FromDays(30);
    private static readonly TimeZoneInfo VietnamTime = ResolveVietnamTime();

    public static string NotifiedKey(Guid deviceId) => $"hishop:known-device:notified:{deviceId:N}";

    public static async Task EnqueueAsync(
        HttpContext context, IdentityDbContext db, IDatabase redis, IConfiguration configuration,
        IDataProtectionProvider dataProtection, User user, KnownDevice device, CancellationToken ct)
    {
        if (!UnfamiliarDevicePolicy.NotificationsEnabled(configuration))
            return;
        if (!await redis.StringSetAsync(NotifiedKey(device.Id), "1", RepeatSuppression, When.NotExists))
            return;

        var english = user.PreferredLanguage?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true;
        var now = DateTimeOffset.UtcNow;
        var local = TimeZoneInfo.ConvertTime(now, VietnamTime);
        var location = device.LastLocation ?? (english ? "unknown" : "không xác định");
        var ip = device.LastIpMasked ?? (english ? "unknown" : "không xác định");
        var link = BuildNotMeLink(configuration, NotMeTokens.Create(dataProtection, user.Id, device.Id));
        var devicesLink = BuildDevicesLink(configuration);
        var when = english
            ? $"{local:dd/MM/yyyy HH:mm} (Vietnam time) / {now:dd/MM/yyyy HH:mm} UTC"
            : $"{local:dd/MM/yyyy HH:mm} (giờ Việt Nam) / {now:dd/MM/yyyy HH:mm} UTC";

        if (user.EmailConfirmed && !string.IsNullOrWhiteSpace(user.Email))
        {
            var subject = english
                ? "New sign-in to your His.Hope account"
                : "Đăng nhập mới vào tài khoản His.Hope của bạn";
            var body = english
                ? $"""
                   Your His.Hope account was just signed in from a device we have not seen before.

                   Device: {device.Name}
                   Browser: {device.Browser}
                   Operating system: {device.Os}
                   Approximate location: {location}
                   IP network: {ip}
                   Time: {when}

                   If this was you, no action is needed.
                   If this was not you, open the link below. It signs out every session, blocks this device and asks you to reset your password:
                   {link}

                   See your devices: {devicesLink}
                   """
                : $"""
                   Tài khoản His.Hope của bạn vừa được đăng nhập từ một thiết bị chưa từng dùng trước đây.

                   Thiết bị: {device.Name}
                   Trình duyệt: {device.Browser}
                   Hệ điều hành: {device.Os}
                   Vị trí gần đúng: {location}
                   Mạng IP: {ip}
                   Thời gian: {when}

                   Nếu đó là bạn, bạn không cần làm gì thêm.
                   Nếu không phải bạn, hãy mở liên kết "Không phải tôi" dưới đây. Hệ thống sẽ đăng xuất mọi phiên, chặn thiết bị này và yêu cầu bạn đặt lại mật khẩu:
                   {link}

                   Xem thiết bị của bạn: {devicesLink}
                   """;
            try
            {
                await IdentityEmailOutbox.EnqueueAsync(redis, new IdentityEmailMessage(
                    user.Email, subject, body, "new_device_sign_in", user.Id, now));
                His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordNewDeviceNotification("email", "queued");
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordNewDeviceNotification("email", "failed");
                throw;
            }
        }

        var userKey = user.Id.ToString();
        if (await db.MobileDeviceRegistrations.AsNoTracking().AnyAsync(item => item.UserId == userKey && item.RevokedAt == null, ct))
        {
            db.PushNotificationOutbox.Add(new PushNotificationOutbox
            {
                UserId = userKey,
                Title = english ? "New sign-in to your account" : "Đăng nhập mới vào tài khoản",
                Body = english
                    ? $"{device.Name} · {location} · {local:HH:mm dd/MM}. Not you? Check your e-mail."
                    : $"{device.Name} · {location} · {local:HH:mm dd/MM}. Không phải bạn? Kiểm tra email."
            });
            try
            {
                await db.SaveChangesAsync(ct);
                His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordNewDeviceNotification("push", "queued");
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordNewDeviceNotification("push", "failed");
                throw;
            }
        }
    }

    public const string SignInPromptPushType = "sign_in_prompt";

    /// <summary>
    /// Push to the user's phone that another device is waiting for approval. The data map
    /// {"type":"sign_in_prompt","promptId":...} lets the app open its approval screen.
    /// </summary>
    public static async Task EnqueueApprovalPushAsync(
        IdentityDbContext db, Guid userId, string deviceName, string? location, string promptId, CancellationToken ct)
    {
        var userKey = userId.ToString();
        if (!await db.MobileDeviceRegistrations.AsNoTracking().AnyAsync(item => item.UserId == userKey && item.RevokedAt == null, ct))
            return;
        db.PushNotificationOutbox.Add(new PushNotificationOutbox
        {
            UserId = userKey,
            Title = "Có phải bạn đang đăng nhập?",
            Body = $"{deviceName} · {location ?? "vị trí không xác định"}. Mở His.Hope trên thiết bị tin cậy và chọn đúng số đang hiển thị.",
            DataJson = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["type"] = SignInPromptPushType,
                ["promptId"] = promptId
            })
        });
        await db.SaveChangesAsync(ct);
    }

    public static string BuildDevicesLink(IConfiguration configuration) =>
        $"{(configuration["OpenIddict:Issuer"] ?? string.Empty).TrimEnd('/')}/Account/Devices";

    public static string BuildNotMeLink(IConfiguration configuration, string token)
    {
        var issuer = (configuration["OpenIddict:Issuer"] ?? string.Empty).TrimEnd('/');
        return $"{issuer}/Account/NotMe?token={Uri.EscapeDataString(token)}";
    }

    private static TimeZoneInfo ResolveVietnamTime()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.CreateCustomTimeZone("Asia/Ho_Chi_Minh", TimeSpan.FromHours(7), "Asia/Ho_Chi_Minh", "ICT");
        }
    }
}

/// <summary>Outcome of one outbox step.</summary>
public enum IdentityEmailOutboxStep
{
    /// <summary>Nothing queued.</summary>
    Empty,
    /// <summary>No real provider (noop/disabled): nothing was taken from the queue.</summary>
    Held,
    Sent,
    /// <summary>Transient failure: the message went to the back of the queue with one more attempt.</summary>
    Retried,
    /// <summary>The provider cannot send yet: the message stays first in the queue, attempts unchanged.</summary>
    Paused,
    /// <summary>Permanent failure, exhausted retries or an unreadable entry.</summary>
    Dropped
}

/// <summary>
/// Sends the queued identity e-mails. While the provider is noop or disabled the queue is
/// left alone (bounded by <see cref="IdentityEmailOutbox.MaxQueued"/>), so enabling a
/// provider later still delivers what was queued; a warning is logged once at startup and
/// the health check / gauges report it. A provider that is configured but cannot send yet
/// (no token in Vault, token rejected) pauses the queue without spending retries. A
/// permanent refusal (invalid address, bounce, suppression) drops the message at once.
/// Other failures are retried with growing delays and dropped after <see cref="MaxAttempts"/>.
/// </summary>
public sealed class IdentityEmailOutboxWorker(
    IConnectionMultiplexer redis,
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<EmailProviderOptions> emailOptions,
    IdentityEmailDeliveryStatus status,
    IHostEnvironment environment,
    ILogger<IdentityEmailOutboxWorker> logger,
    string? outboxKey = null) : BackgroundService
{
    public const int MaxAttempts = 5;
    private static readonly TimeSpan[] RetryDelays =
        [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5)];
    private static readonly TimeSpan HeldPollInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PausedInterval = TimeSpan.FromMinutes(1);

    private readonly string key = string.IsNullOrWhiteSpace(outboxKey) ? IdentityEmailOutbox.Key : outboxKey;
    private TimeSpan nextRetryDelay = TimeSpan.Zero;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStartupState();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var step = await ProcessOneAsync(stoppingToken);
                var delay = step switch
                {
                    IdentityEmailOutboxStep.Empty => TimeSpan.FromSeconds(2),
                    IdentityEmailOutboxStep.Held => HeldPollInterval,
                    IdentityEmailOutboxStep.Paused => PausedInterval,
                    IdentityEmailOutboxStep.Retried => nextRetryDelay,
                    _ => TimeSpan.Zero
                };
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Identity e-mail outbox iteration failed");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private void LogStartupState()
    {
        var options = emailOptions.CurrentValue;
        if (options.DeliversMail)
        {
            logger.LogInformation("Identity e-mail outbox delivers through provider {Provider}.", options.Provider);
            return;
        }
        if (environment.IsProduction())
            logger.LogWarning(
                "ExternalProviders:Email is {State} (provider {Provider}): new-device, \"not me\" and password-reset e-mails are NOT delivered. " +
                "They stay in the Redis outbox (at most {MaxQueued}) until a provider is configured.",
                options.Enabled ? "enabled" : "disabled", options.Provider, IdentityEmailOutbox.MaxQueued);
        else
            logger.LogInformation("Identity e-mail provider is {Provider}; queued e-mails are kept, not sent.", options.Provider);
    }

    /// <summary>One step of the worker loop, without its waits.</summary>
    public async Task<IdentityEmailOutboxStep> ProcessOneAsync(CancellationToken ct)
    {
        var database = redis.GetDatabase();
        status.SetQueueDepth(await database.ListLengthAsync(key));
        if (!emailOptions.CurrentValue.DeliversMail)
            return IdentityEmailOutboxStep.Held;

        var raw = await database.ListRightPopAsync(key);
        if (!raw.HasValue)
            return IdentityEmailOutboxStep.Empty;

        IdentityEmailMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<IdentityEmailMessage>(raw.ToString());
        }
        catch (JsonException exception)
        {
            logger.LogError(exception, "Dropped an unreadable identity e-mail outbox entry");
            IdentityEmailMetrics.Dropped("unreadable");
            return IdentityEmailOutboxStep.Dropped;
        }
        if (message is null)
        {
            IdentityEmailMetrics.Dropped("unreadable");
            return IdentityEmailOutboxStep.Dropped;
        }

        try
        {
            using var scope = scopeFactory.CreateScope();
            var sender = scope.ServiceProvider.GetRequiredService<His.Hope.IdentityService.Application.Interfaces.IEmailSender>();
            await sender.SendAsync(message.To, message.Subject, message.Body, ct);
            if (status.ProviderUnavailable)
                logger.LogInformation("Identity e-mail provider is sending again.");
            status.ProviderUnavailable = false;
            IdentityEmailMetrics.Sent();
            logger.LogInformation("Identity e-mail {Kind} sent for user {UserId}.", message.Kind, message.UserId);
            return IdentityEmailOutboxStep.Sent;
        }
        catch (ExternalEmailPermanentFailureException exception)
        {
            logger.LogWarning("Identity e-mail {Kind} for user {UserId} to {Recipient} was refused permanently ({Code}); dropped.",
                message.Kind, message.UserId, ExternalEmailAddress.Mask(message.To), exception.Code);
            IdentityEmailMetrics.Dropped("permanent_failure");
            return IdentityEmailOutboxStep.Dropped;
        }
        catch (ExternalProviderNotConfiguredException exception)
        {
            // Back where it was (the right end is the next one out); no attempt is spent.
            await database.ListRightPushAsync(key, raw);
            if (!status.ProviderUnavailable)
                logger.LogWarning("Identity e-mail provider {Provider} cannot send yet: {Reason}. The outbox is paused; nothing is dropped.",
                    emailOptions.CurrentValue.Provider, exception.Message);
            status.ProviderUnavailable = true;
            return IdentityEmailOutboxStep.Paused;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (message.Attempts + 1 >= MaxAttempts)
            {
                logger.LogError(exception, "Identity e-mail {Kind} for user {UserId} failed {Attempts} times; dropped.",
                    message.Kind, message.UserId, message.Attempts + 1);
                IdentityEmailMetrics.Dropped("attempts_exhausted");
                return IdentityEmailOutboxStep.Dropped;
            }
            logger.LogWarning(exception, "Identity e-mail {Kind} for user {UserId} failed; will retry.", message.Kind, message.UserId);
            await database.ListLeftPushAsync(key, JsonSerializer.Serialize(message with { Attempts = message.Attempts + 1 }));
            nextRetryDelay = RetryDelays[Math.Min(message.Attempts, RetryDelays.Length - 1)];
            return IdentityEmailOutboxStep.Retried;
        }
    }
}
