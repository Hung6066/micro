using Microsoft.AspNetCore.Identity;

namespace His.Hope.IdentityService.Domain.Entities;

public class User : IdentityUser<Guid>
{
    public User()
    {
        Id = Guid.NewGuid();
        SecurityStamp = Guid.NewGuid().ToString();
    }

    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string? MiddleName { get; set; }
    public string? LicenseNumber { get; set; }
    public string? Specialty { get; set; }
    public string PreferredLanguage { get; set; } = "vi-VN";

    public ICollection<UserFacility> FacilityMemberships { get; set; } = new List<UserFacility>();

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }

    // SECURITY: Account lockout
    public int FailedLoginAttempts { get; set; }
    public new DateTime? LockoutEnd { get; set; }

    // SECURITY: Password policy
    public DateTime? LastPasswordChangedAt { get; set; }

    // SECURITY: legacy single trusted-device token. Read once to move a matching
    // browser into the known_devices registry, then cleared.
    public string? TrustedDeviceToken { get; set; }

    /// <summary>
    /// Set by "Không phải tôi": password sign-in issues no session until the password is
    /// reset or changed.
    /// </summary>
    public bool PasswordChangeRequired { get; set; }

    public ICollection<UserPasswordHistory> PasswordHistory { get; set; } = new List<UserPasswordHistory>();

    public string FullName
    {
        get
        {
            var parts = new[] { LastName, MiddleName, FirstName }
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .ToArray();
            return parts.Length > 0 ? string.Join(" ", parts) : string.Empty;
        }
    }

    public override bool Equals(object? obj) =>
        obj is User other && Id == other.Id;

    public override int GetHashCode() => Id.GetHashCode();

    public static bool operator ==(User? left, User? right) =>
        ReferenceEquals(left, right) || (left is not null && right is not null && left.Id == right.Id);

    public static bool operator !=(User? left, User? right) => !(left == right);
}

public class Role : IdentityRole<Guid>
{
    public Role()
    {
        Id = Guid.NewGuid();
    }

    public string? Description { get; set; }

    /// <summary>
    /// Indicates whether this is a system role that cannot be deleted.
    /// System roles include Admin, Provider, Nurse, etc.
    /// </summary>
    public bool IsSystem { get; set; }

    /// <summary>Governance owner and lifecycle metadata for the role template.</summary>
    public string Owner { get; set; } = "identity-service";
    public int AuthorizationVersion { get; set; } = 1;
    public string RiskTier { get; set; } = "standard";
    public int ReviewCadenceDays { get; set; } = 180;
    public string LifecycleStatus { get; set; } = "active";
    public DateTime? PublishedAt { get; set; }
    public string? PublishedBy { get; set; }

    /// <summary>
    /// When the role was created.
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // Navigation
    public ICollection<RolePermission> RolePermissions { get; set; } = new List<RolePermission>();
    public ICollection<RoleTemplateVersion> TemplateVersions { get; set; } = new List<RoleTemplateVersion>();

    public override bool Equals(object? obj) =>
        obj is Role other && Id == other.Id;

    public override int GetHashCode() => Id.GetHashCode();

    public static bool operator ==(Role? left, Role? right) =>
        ReferenceEquals(left, right) || (left is not null && right is not null && left.Id == right.Id);

    public static bool operator !=(Role? left, Role? right) => !(left == right);
}
