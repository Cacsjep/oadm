using Oadm.Sdk.Devices;

namespace Oadm.Sdk.Plugins;

/// <summary>
/// The AXIS Virtual Loan Tool with the MyAxis sign-in of one user (SDK 0.17.0, docs/spec/development-center.md). The host
/// makes the calls with that user's session, which never reaches the plugin (docs/spec/myaxis.md rules 4 and 5). Every
/// method throws <see cref="AxisServiceException"/> with the message for the user when the user is not signed in, the
/// sign-in expired, Axis refused or the network failed.
/// </summary>
public interface IAxisLoans
{
    /// <summary>Whether the user is signed in to MyAxis (as last known; an expired session is found by a call).</summary>
    bool HasSession { get; }

    /// <summary>The products of the Virtual Loan Tool. Devices on loan to this user are not in it.</summary>
    Task<IReadOnlyList<AxisLoanProduct>> ProductsAsync(CancellationToken ct);

    /// <summary>This user's loans, also scheduled and ended ones as far as Axis lists them.</summary>
    Task<IReadOnlyList<AxisLoan>> LoansAsync(CancellationToken ct);

    /// <summary>Loans one product. Audited with the user.</summary>
    Task<AxisLoan> CreateAsync(AxisLoanRequest request, CancellationToken ct);

    /// <summary>Returns a loan of this user early. Audited with the user.</summary>
    Task ReturnAsync(int loanId, CancellationToken ct);

    /// <summary>The password of a loan of this user, for Copy password only (never stored, never logged). Audited.</summary>
    Task<string> PasswordAsync(int loanId, CancellationToken ct);

    /// <summary>
    /// Adds the camera of an active loan of this user to OADM like Add manually: the loan's HTTPS address
    /// (<c>https://host:httpsPort</c>), the loan's user and password as its login (not in the credential list),
    /// <paramref name="tags"/> (created when missing) and the loan's RTSP port. A device at the same address that OADM
    /// manages already keeps its record (<see cref="DeviceAutoAddResult.AlreadyManaged"/> with its id). Never throws for
    /// device errors.
    /// </summary>
    Task<DeviceAutoAddOutcome> AddToOadmAsync(int loanId, IReadOnlyList<string> tags, string source, CancellationToken ct);
}

/// <summary>ACAP Developer Mode from Axis with the MyAxis sign-in of one user (SDK 0.17.0, docs/spec/development-center.md).</summary>
public interface IAxisDeveloperMode
{
    /// <summary>Whether the user is signed in to MyAxis.</summary>
    bool HasSession { get; }

    /// <summary>
    /// Checks the camera's serial number and owner authentication key with Axis, then gets the Developer Mode app signed
    /// for that one camera. Throws <see cref="AxisServiceException"/> (Axis's refusal, sign-in, network).
    /// </summary>
    Task<AxisDeveloperModeApp> GetAppAsync(string serial, string oak, CancellationToken ct);

    /// <summary>The vendor ID the user's unsigned apps must use; null when Axis does not say.</summary>
    Task<string?> VendorIdAsync(CancellationToken ct);
}

/// <summary>A Developer Mode app (<c>.eap</c>) for one camera.</summary>
/// <param name="FileName">The file name Axis gave.</param>
/// <param name="Content">The package.</param>
public sealed record AxisDeveloperModeApp(string FileName, byte[] Content);

/// <summary>A product of the Virtual Loan Tool.</summary>
/// <param name="Id">The product's number in the Virtual Loan Tool.</param>
/// <param name="Model">The model name, e.g. "AXIS P3265-LVE".</param>
/// <param name="Type">The kind of device, as Axis names it (e.g. dome or bullet camera).</param>
/// <param name="ImageUrl">A picture of the product, or null.</param>
/// <param name="AxisOs">The AXIS OS version it runs when nothing else is chosen.</param>
/// <param name="AxisOsVersions">The AXIS OS versions a loan can choose.</param>
/// <param name="Platform">The chip, e.g. "ARTPEC-8".</param>
/// <param name="Architecture">The CPU architecture, e.g. "aarch64".</param>
/// <param name="Resolution">The image resolution, or null when Axis gives none.</param>
/// <param name="SdCard">True when it has an SD card.</param>
/// <param name="AudioIn">True when it has an audio input; null when Axis does not say.</param>
/// <param name="ReleaseYear">The year it came out, or null.</param>
/// <param name="Available">True when a loan can start now.</param>
/// <param name="AvailableAt">When it is free again while it is not available, or null.</param>
public sealed record AxisLoanProduct(
    int Id,
    string Model,
    string Type,
    string? ImageUrl,
    string AxisOs,
    IReadOnlyList<string> AxisOsVersions,
    string Platform,
    string Architecture,
    string? Resolution,
    bool SdCard,
    bool? AudioIn,
    int? ReleaseYear,
    bool Available,
    DateTimeOffset? AvailableAt);

/// <summary>The status of a loan, as the Virtual Loan Tool numbers it.</summary>
public enum AxisLoanStatus
{
    /// <summary>Ready to use.</summary>
    Active = 1,
    /// <summary>The loan time is over.</summary>
    Expired = 2,
    /// <summary>Returned early.</summary>
    Cancelled = 3,
    /// <summary>Starts later.</summary>
    Scheduled = 4,
    /// <summary>The camera installs the chosen AXIS OS (a minute or two at the start).</summary>
    UpgradingOs = 5,
}

/// <summary>A loan of the user. Never holds the password (<see cref="IAxisLoans.PasswordAsync"/>).</summary>
/// <param name="Id">The loan's number in the Virtual Loan Tool.</param>
/// <param name="ProductId">The loaned product's <see cref="AxisLoanProduct.Id"/>.</param>
/// <param name="Model">The model name.</param>
/// <param name="Type">The kind of device, as Axis names it.</param>
/// <param name="ImageUrl">A picture of the product, or null.</param>
/// <param name="AxisOs">The AXIS OS version the loan runs.</param>
/// <param name="Status">Active, scheduled, upgrading, expired or returned.</param>
/// <param name="Start">When the loan starts.</param>
/// <param name="End">When the loan ends.</param>
/// <param name="Host">The address the device is reached at.</param>
/// <param name="HttpPort">The port of its web interface over HTTP.</param>
/// <param name="HttpsPort">The port of its web interface over HTTPS.</param>
/// <param name="RtspPort">The port of its video streams (RTSP).</param>
/// <param name="SshPort">The port of SSH.</param>
/// <param name="UserName">The user name to sign in on the device.</param>
public sealed record AxisLoan(
    int Id,
    int ProductId,
    string Model,
    string Type,
    string? ImageUrl,
    string AxisOs,
    AxisLoanStatus Status,
    DateTimeOffset Start,
    DateTimeOffset End,
    string Host,
    int HttpPort,
    int HttpsPort,
    int RtspPort,
    int SshPort,
    string UserName);

/// <summary>The unit of a loan's duration.</summary>
public enum AxisLoanUnit
{
    /// <summary>Hours.</summary>
    Hours = 0,
    /// <summary>Days.</summary>
    Days = 1,
}

/// <summary>A new loan.</summary>
/// <param name="ProductId">The product's <see cref="AxisLoanProduct.Id"/>.</param>
/// <param name="AxisOs">One of the product's <see cref="AxisLoanProduct.AxisOsVersions"/>.</param>
/// <param name="Start">Now or later (a scheduled loan).</param>
/// <param name="Count">How many hours or days, at least 1.</param>
/// <param name="Unit">Hours or days.</param>
/// <param name="Reason">"ACAP test", "AXIS OS Test", "Integration test", "Feature test device" or "Other: text".</param>
public sealed record AxisLoanRequest(int ProductId, string AxisOs, DateTimeOffset Start, int Count, AxisLoanUnit Unit, string Reason);

/// <summary>A call to an Axis service failed; <see cref="Exception.Message"/> is for the user.</summary>
public sealed class AxisServiceException : Exception
{
    /// <summary>Creates the exception.</summary>
    public AxisServiceException(string message, bool signInExpired = false, Exception? inner = null) : base(message, inner) =>
        SignInExpired = signInExpired;

    /// <summary>Axis refused the session: the user must sign in to MyAxis again.</summary>
    public bool SignInExpired { get; }
}

/// <summary>Texts of the Axis services, the same for the host and the fakes.</summary>
public static class AxisServiceTexts
{
    /// <summary>No MyAxis sign-in.</summary>
    public const string SignIn = "Sign in to MyAxis to loan devices.";

    /// <summary>The sign-in expired.</summary>
    public const string Expired = AxisDownloadTexts.Expired;

    /// <summary>SDK 0.17.0: Axis refused the call (403) but the sign-in is valid: the account lacks access to the service.</summary>
    public const string NoAccess = "Your MyAxis account has no access to this Axis service.";

    /// <summary>Older hosts.</summary>
    public const string NotSupported = "This server cannot reach the Axis loan and Developer Mode services. Update OADM.";
}
