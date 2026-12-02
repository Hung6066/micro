namespace His.Hope.IdentityService.Application.DTOs;

public record ForgotPasswordRequest(string Email);

public record ResetPasswordRequest(string Email, string Token, string NewPassword);

public record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public record VerifyEmailRequest(string Email, string Token);

/// <summary>
/// One live browser session of the signed-in user. <c>DeviceInfo</c> is the known-device name
/// (browser and OS) and <c>IpAddress</c> its masked last address; <c>LastActivity</c> is kept for
/// older clients and equals <c>ExpiresAt</c>.
/// </summary>
public record SessionInfo(
    string SessionId,
    string? DeviceInfo,
    string? IpAddress,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastActivity,
    bool IsCurrent,
    DateTimeOffset? ExpiresAt = null,
    string? Location = null,
    DateTimeOffset? LastSeenAt = null);
