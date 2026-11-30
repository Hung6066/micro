using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Api.KnownDevices;

/// <summary>
/// A "Có phải bạn không?" prompt: bound to one pending sign-in (PendingId + SessionId +
/// UserId, like the native mobile approval ticket). The signing-in browser shows only
/// <see cref="CorrectNumber"/>; the trusted device sees <see cref="Choices"/>.
/// </summary>
public sealed record DeviceApprovalPrompt(
    string Id,
    Guid UserId,
    string PendingId,
    string SessionId,
    string? RequestingDeviceHash,
    int CorrectNumber,
    int[] Choices,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    string Browser,
    string Os,
    string DeviceName,
    string? ApproximateLocation,
    string? LastIpMasked);

public static class DeviceApprovalPrompts
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan DenialWindow = TimeSpan.FromMinutes(10);
    public const int MaxDenials = 3;

    public const string Approved = "approved";
    public const string Denied = "denied";

    private static string PromptKey(string id) => $"hishop:device-approval:prompt:{id}";
    private static string DecisionKey(string id) => $"hishop:device-approval:decision:{id}";
    private static string UserIndexKey(Guid userId) => $"hishop:device-approval:user:{userId:N}";
    private static string DenialKey(string pendingId) => $"hishop:device-approval:denied:{pendingId}";

    public static string NewId() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(18));

    public static async Task SaveAsync(IDatabase redis, DeviceApprovalPrompt prompt)
    {
        await redis.StringSetAsync(PromptKey(prompt.Id), JsonSerializer.Serialize(prompt), Lifetime);
        await redis.SetAddAsync(UserIndexKey(prompt.UserId), prompt.Id);
        await redis.KeyExpireAsync(UserIndexKey(prompt.UserId), Lifetime);
    }

    public static async Task<DeviceApprovalPrompt?> GetAsync(IDatabase redis, string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64)
            return null;
        var raw = await redis.StringGetAsync(PromptKey(id));
        if (!raw.HasValue)
            return null;
        try
        {
            var prompt = JsonSerializer.Deserialize<DeviceApprovalPrompt>(raw.ToString());
            return prompt is not null && prompt.ExpiresAt > DateTimeOffset.UtcNow ? prompt : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Live prompts of the user that nobody has answered yet.</summary>
    public static async Task<IReadOnlyList<DeviceApprovalPrompt>> ListOpenAsync(IDatabase redis, Guid userId)
    {
        var prompts = new List<DeviceApprovalPrompt>();
        foreach (var member in await redis.SetMembersAsync(UserIndexKey(userId)))
        {
            var prompt = await GetAsync(redis, member.ToString());
            if (prompt is null)
            {
                await redis.SetRemoveAsync(UserIndexKey(userId), member);
                continue;
            }
            if (prompt.UserId == userId && await GetDecisionAsync(redis, prompt.Id) is null)
                prompts.Add(prompt);
        }
        return prompts.OrderBy(prompt => prompt.CreatedAt).ToList();
    }

    public static async Task<string?> GetDecisionAsync(IDatabase redis, string id)
    {
        var raw = await redis.StringGetAsync(DecisionKey(id));
        return raw.HasValue ? raw.ToString() : null;
    }

    /// <summary>The first decision wins; false when the prompt was already answered.</summary>
    public static Task<bool> TryDecideAsync(IDatabase redis, DeviceApprovalPrompt prompt, string decision)
    {
        var remaining = prompt.ExpiresAt - DateTimeOffset.UtcNow;
        return redis.StringSetAsync(DecisionKey(prompt.Id), decision,
            remaining > TimeSpan.Zero ? remaining : TimeSpan.FromSeconds(1), When.NotExists);
    }

    public static async Task RecordDenialAsync(IDatabase redis, string pendingId)
    {
        var count = await redis.StringIncrementAsync(DenialKey(pendingId));
        if (count == 1)
            await redis.KeyExpireAsync(DenialKey(pendingId), DenialWindow);
    }

    public static async Task<bool> IsBlockedAsync(IDatabase redis, string pendingId)
    {
        var raw = await redis.StringGetAsync(DenialKey(pendingId));
        return raw.HasValue && long.TryParse(raw.ToString(), out var count) && count >= MaxDenials;
    }

    public static async Task DeleteAsync(IDatabase redis, DeviceApprovalPrompt prompt)
    {
        await redis.KeyDeleteAsync([PromptKey(prompt.Id), DecisionKey(prompt.Id)]);
        await redis.SetRemoveAsync(UserIndexKey(prompt.UserId), prompt.Id);
    }
}
