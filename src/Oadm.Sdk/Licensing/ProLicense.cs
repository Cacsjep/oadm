namespace Oadm.Sdk.Licensing;

// OADM PRO was removed in OADM 5.5 (SDK 0.17.0): every plugin is free. These types stay only so that plugins built against
// an older SDK keep loading; the host always reports PRO as active.

/// <summary>Kept for plugins built against an older SDK. OADM has no PRO mode any more: the state is always Active.</summary>
[Obsolete("OADM PRO was removed in OADM 5.5: every plugin is free. The state is always Active.")]
public enum ProLicenseStatus
{
    /// <summary>Not used any more.</summary>
    None = 0,

    /// <summary>The only state the host reports.</summary>
    Active = 1,

    /// <summary>Not used any more.</summary>
    Expired = 2,

    /// <summary>Not used any more.</summary>
    WrongServer = 3,

    /// <summary>Not used any more.</summary>
    Invalid = 4,
}

#pragma warning disable CS0618 // The compatibility types refer to each other.

/// <summary>Kept for plugins built against an older SDK. OADM has no PRO mode any more: <see cref="Active"/> is what hosts report.</summary>
/// <param name="Status">Always <see cref="ProLicenseStatus.Active"/> on OADM 5.5 and later.</param>
/// <param name="Reason">"Active".</param>
/// <param name="Customer">Not used any more.</param>
/// <param name="Plan">Not used any more.</param>
/// <param name="MaxDevices">Not used any more.</param>
/// <param name="Expires">Not used any more.</param>
/// <param name="IsTrial">Not used any more.</param>
[Obsolete("OADM PRO was removed in OADM 5.5: every plugin is free. IsActive is always true.")]
public sealed record ProLicenseInfo(
    ProLicenseStatus Status,
    string Reason,
    string? Customer = null,
    string? Plan = null,
    long? MaxDevices = null,
    DateOnly? Expires = null,
    bool IsTrial = false)
{
    /// <summary>True on OADM 5.5 and later.</summary>
    public bool IsActive => Status == ProLicenseStatus.Active;

    /// <summary>Always false: there is no trial any more.</summary>
    public bool TrialAvailable { get; init; }

    /// <summary>Kept for older plugins.</summary>
    public static ProLicenseInfo None { get; } = new(ProLicenseStatus.None, "No license");

    /// <summary>What the host reports: active, no plan, no limit, no end.</summary>
    public static ProLicenseInfo Active { get; } = new(ProLicenseStatus.Active, "Active");
}

/// <summary>Kept for plugins built against an older SDK (<c>ICorePluginContext.Pro</c>, <c>ITaskExecutionContext.Pro</c>).</summary>
[Obsolete("OADM PRO was removed in OADM 5.5: every plugin is free. IsActive is always true.")]
public interface IProLicense
{
    /// <summary>Always <see cref="ProLicenseInfo.Active"/>.</summary>
    ProLicenseInfo Current { get; }

    /// <summary>Never raised.</summary>
    event EventHandler? Changed;

    /// <summary>Always true.</summary>
    bool IsActive => Current.IsActive;
}

/// <summary>The <see cref="IProLicense"/> every host hands out: always active, never changes.</summary>
[Obsolete("OADM PRO was removed in OADM 5.5: every plugin is free. IsActive is always true.")]
public sealed class AlwaysActiveProLicense : IProLicense
{
    /// <summary>The one instance.</summary>
    public static AlwaysActiveProLicense Instance { get; } = new();

    private AlwaysActiveProLicense()
    {
    }

    /// <inheritdoc />
    public ProLicenseInfo Current => ProLicenseInfo.Active;

    /// <inheritdoc />
    public event EventHandler? Changed
    {
        add { }
        remove { }
    }
}

#pragma warning restore CS0618
