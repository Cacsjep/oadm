using System.Collections.Concurrent;
using System.Globalization;

using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;

namespace Oadm.Sdk.Testing;

/// <summary>
/// <see cref="IAxisLoans"/> for plugin tests (SDK 0.17.0): the Virtual Loan Tool of one user in memory. <see cref="Products"/>
/// are offered; <see cref="CreateAsync"/> makes a loan at <c>195.60.68.14</c> (ports by the loan id: 1xxxx HTTP, 4xxxx HTTPS,
/// 3xxxx RTSP, 2xxxx SSH), Active when it starts now, else Scheduled; <see cref="ReturnAsync"/> sets it Cancelled.
/// <see cref="AddToOadmAsync"/> adds a <see cref="FakeDevice"/> to the given <see cref="FakeCoreContext"/> at the loan's HTTPS
/// address with the tags (a device already at that address answers <see cref="DeviceAutoAddResult.AlreadyManaged"/>). Like the
/// host every call throws <see cref="AxisServiceException"/> without a session, after <see cref="Expire"/> (sign-in expired),
/// with <see cref="Failure"/>, for a product in <see cref="Refusals"/> and for another user's loan. Every call is in
/// <see cref="Calls"/>; passwords are never in it.
/// </summary>
public sealed class FakeAxisLoans : IAxisLoans
{
    /// <summary>The address of every loan camera.</summary>
    public const string Host = "195.60.68.14";

    private readonly FakeCoreContext? _core;
    private readonly TimeProvider _time;
    private readonly ConcurrentQueue<string> _calls = new();
    private readonly ConcurrentDictionary<int, string> _passwords = new();
    private int _nextId = 1000;
    private volatile bool _expired;

    /// <summary>A Virtual Loan Tool whose cameras <see cref="AddToOadmAsync"/> adds to <paramref name="core"/> (none: added nowhere).</summary>
    public FakeAxisLoans(FakeCoreContext? core = null, TimeProvider? time = null)
    {
        _core = core;
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public bool HasSession { get; set; } = true;

    /// <summary>The products offered.</summary>
    public List<AxisLoanProduct> Products { get; } = [];

    /// <summary>The user's loans by id.</summary>
    public ConcurrentDictionary<int, AxisLoan> Loans { get; } = new();

    /// <summary>Axis refuses a loan of these products with the message.</summary>
    public ConcurrentDictionary<int, string> Refusals { get; } = new();

    /// <summary>When set, every call fails with this exception (e.g. a network error).</summary>
    public Exception? Failure { get; set; }

    /// <summary>What <see cref="AddToOadmAsync"/> answers instead of adding a device; null: it adds one.</summary>
    public Func<AxisLoan, DeviceAutoAddOutcome>? AddOutcome { get; set; }

    /// <summary>The user name of every loan.</summary>
    public string UserName { get; set; } = "vlt-user";

    /// <summary>Every call in order: "products", "loans", "create 12", "return 1000", "password 1000", "add 1000".</summary>
    public IReadOnlyList<string> Calls => [.. _calls];

    /// <summary>Every request of <see cref="CreateAsync"/>.</summary>
    public ConcurrentQueue<AxisLoanRequest> Requests { get; } = new();

    /// <summary>The sign-in expires: the next call fails with <see cref="AxisServiceTexts.Expired"/> and the session is gone.</summary>
    public void Expire() => _expired = true;

    /// <summary>Adds a loan as Axis lists it; returns it.</summary>
    public AxisLoan Add(AxisLoan loan)
    {
        ArgumentNullException.ThrowIfNull(loan);
        Loans[loan.Id] = loan;
        return loan;
    }

    /// <summary>A loan of <paramref name="model"/> from <paramref name="start"/> to <paramref name="end"/> (ports by its id).</summary>
    public AxisLoan Loan(int id, string model, string axisOs, AxisLoanStatus status, DateTimeOffset start, DateTimeOffset end) =>
        new(id, 1, model, "Box camera", null, axisOs, status, start, end, Host, 10000 + id, 40000 + id, 30000 + id, 20000 + id, UserName);

    /// <summary>Changes the status of a loan (Axis's own course: Scheduled, Upgrading AXIS OS, Active, Expired).</summary>
    public void SetStatus(int loanId, AxisLoanStatus status)
    {
        if (Loans.TryGetValue(loanId, out var loan))
        {
            Loans[loanId] = loan with { Status = status };
        }
    }

    /// <summary>The loan is no longer in the user's list.</summary>
    public void Forget(int loanId) => Loans.TryRemove(loanId, out _);

    /// <inheritdoc />
    public Task<IReadOnlyList<AxisLoanProduct>> ProductsAsync(CancellationToken ct)
    {
        Enter("products", ct);
        return Task.FromResult<IReadOnlyList<AxisLoanProduct>>([.. Products]);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<AxisLoan>> LoansAsync(CancellationToken ct)
    {
        Enter("loans", ct);
        return Task.FromResult<IReadOnlyList<AxisLoan>>([.. Loans.Values.OrderBy(l => l.Id)]);
    }

    /// <inheritdoc />
    public Task<AxisLoan> CreateAsync(AxisLoanRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Enter("create " + request.ProductId.ToString(CultureInfo.InvariantCulture), ct);
        Requests.Enqueue(request);
        if (Refusals.TryGetValue(request.ProductId, out var refusal))
        {
            throw new AxisServiceException(refusal);
        }

        var product = Products.FirstOrDefault(p => p.Id == request.ProductId) ?? throw new AxisServiceException("The product is not offered.");
        var now = _time.GetUtcNow();
        var start = request.Start < now ? now : request.Start;
        var end = start + (request.Unit == AxisLoanUnit.Days ? TimeSpan.FromDays(request.Count) : TimeSpan.FromHours(request.Count));
        var id = Interlocked.Increment(ref _nextId);
        var loan = new AxisLoan(id, product.Id, product.Model, product.Type, product.ImageUrl, request.AxisOs,
            start <= now ? AxisLoanStatus.Active : AxisLoanStatus.Scheduled, start, end, Host, 10000 + id, 40000 + id, 30000 + id, 20000 + id, UserName);
        Loans[id] = loan;
        _passwords[id] = "pw-" + id.ToString(CultureInfo.InvariantCulture);
        return Task.FromResult(loan);
    }

    /// <inheritdoc />
    public Task ReturnAsync(int loanId, CancellationToken ct)
    {
        Enter("return " + loanId.ToString(CultureInfo.InvariantCulture), ct);
        var loan = Own(loanId);
        Loans[loanId] = loan with { Status = AxisLoanStatus.Cancelled, End = _time.GetUtcNow() };
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<string> PasswordAsync(int loanId, CancellationToken ct)
    {
        Enter("password " + loanId.ToString(CultureInfo.InvariantCulture), ct);
        Own(loanId);
        return Task.FromResult(_passwords.GetOrAdd(loanId, id => "pw-" + id.ToString(CultureInfo.InvariantCulture)));
    }

    /// <inheritdoc />
    public Task<DeviceAutoAddOutcome> AddToOadmAsync(int loanId, IReadOnlyList<string> tags, string source, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tags);
        Enter("add " + loanId.ToString(CultureInfo.InvariantCulture), ct);
        var loan = Own(loanId);
        if (AddOutcome is { } outcome)
        {
            return Task.FromResult(outcome(loan));
        }

        var address = loan.Host + ":" + loan.HttpsPort.ToString(CultureInfo.InvariantCulture);
        if (_core is null)
        {
            return Task.FromResult(new DeviceAutoAddOutcome(DeviceAutoAddResult.Added, Guid.NewGuid(), "Added."));
        }

        lock (_core.DeviceList)
        {
            if (_core.DeviceList.Find(d => string.Equals(d.Address, address, StringComparison.OrdinalIgnoreCase)) is { } existing)
            {
                return Task.FromResult(new DeviceAutoAddOutcome(DeviceAutoAddResult.AlreadyManaged, existing.Id, "OADM manages this device already."));
            }

            var device = _core.Add(new FakeDevice
            {
                Address = address,
                Serial = "B8A44F" + loanId.ToString("X6", CultureInfo.InvariantCulture),
                Model = loan.Model,
                FirmwareVersion = loan.AxisOs,
                Status = DeviceStatus.Unknown,
                Tags = [.. tags],
                CredentialUserName = loan.UserName,
            });
            return Task.FromResult(new DeviceAutoAddOutcome(DeviceAutoAddResult.Added, device.Id, "Added."));
        }
    }

    private AxisLoan Own(int loanId) =>
        Loans.TryGetValue(loanId, out var loan) ? loan : throw new AxisServiceException("This loan is not one of yours.");

    private void Enter(string call, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _calls.Enqueue(call);
        if (_expired)
        {
            _expired = false;
            HasSession = false;
            throw new AxisServiceException(AxisServiceTexts.Expired, signInExpired: true);
        }

        if (!HasSession)
        {
            throw new AxisServiceException(AxisServiceTexts.SignIn, signInExpired: true);
        }

        if (Failure is { } failure)
        {
            throw failure;
        }
    }
}

/// <summary>
/// <see cref="IAxisDeveloperMode"/> for plugin tests (SDK 0.17.0): Axis's Developer Mode service in memory. <see cref="Apps"/>
/// holds the app per serial number; a camera without one, a key other than <see cref="ExpectedOak"/> (when set) or a
/// <see cref="Refusal"/> fails with <see cref="AxisServiceException"/> (Axis's message), like a missing session and
/// <see cref="Expire"/>. <see cref="Requests"/> lists the serial numbers asked for; the keys are only counted, never kept.
/// </summary>
public sealed class FakeAxisDeveloperMode : IAxisDeveloperMode
{
    private readonly ConcurrentQueue<string> _requests = new();
    private int _keys;
    private volatile bool _expired;

    /// <inheritdoc />
    public bool HasSession { get; set; } = true;

    /// <summary>The Developer Mode app of each camera by serial number.</summary>
    public ConcurrentDictionary<string, AxisDeveloperModeApp> Apps { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The only key Axis accepts; null: any key.</summary>
    public string? ExpectedOak { get; set; }

    /// <summary>When set, Axis refuses every request with this message.</summary>
    public string? Refusal { get; set; }

    /// <summary>What <see cref="VendorIdAsync"/> answers.</summary>
    public string? VendorId { get; set; } = "4b";

    /// <summary>The serial numbers <see cref="GetAppAsync"/> was asked for, in order.</summary>
    public IReadOnlyList<string> Requests => [.. _requests];

    /// <summary>How many keys reached Axis (the key itself is never kept).</summary>
    public int KeysSent => Volatile.Read(ref _keys);

    /// <summary>The sign-in expires: the next call fails with <see cref="AxisServiceTexts.Expired"/>.</summary>
    public void Expire() => _expired = true;

    /// <inheritdoc />
    public Task<AxisDeveloperModeApp> GetAppAsync(string serial, string oak, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        Enter(ct);
        _requests.Enqueue(serial);
        if (!string.IsNullOrEmpty(oak))
        {
            Interlocked.Increment(ref _keys);
        }

        if (Refusal is { } refusal)
        {
            throw new AxisServiceException(refusal);
        }

        if (ExpectedOak is { } expected && !string.Equals(expected, oak, StringComparison.Ordinal))
        {
            throw new AxisServiceException("The owner authentication key is not valid for this serial number.");
        }

        return Apps.TryGetValue(serial, out var app)
            ? Task.FromResult(app)
            : throw new AxisServiceException("Axis has no Developer Mode app for this serial number.");
    }

    /// <inheritdoc />
    public Task<string?> VendorIdAsync(CancellationToken ct)
    {
        Enter(ct);
        return Task.FromResult(VendorId);
    }

    private void Enter(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_expired)
        {
            _expired = false;
            HasSession = false;
            throw new AxisServiceException(AxisServiceTexts.Expired, signInExpired: true);
        }

        if (!HasSession)
        {
            throw new AxisServiceException(AxisServiceTexts.SignIn, signInExpired: true);
        }
    }
}

/// <summary>
/// <see cref="IDeviceAutoAdd"/> for plugin tests: <see cref="AddAsync"/> answers <see cref="AddResult"/>, <see cref="FollowAsync"/>
/// <see cref="DeviceFollowResult.NotManaged"/>, and <see cref="RemoveAsync"/> (SDK 0.17.0) removes the device from the given
/// <see cref="FakeCoreContext"/> like Remove device (its tasks are not modelled). <see cref="Removed"/> lists the removed ids.
/// </summary>
public sealed class FakeDeviceAutoAdd : IDeviceAutoAdd
{
    private readonly FakeCoreContext? _core;
    private readonly ConcurrentQueue<Guid> _removed = new();

    /// <summary>An automatic add that removes from <paramref name="core"/> (none: it only records).</summary>
    public FakeDeviceAutoAdd(FakeCoreContext? core = null)
    {
        _core = core;
    }

    /// <summary>What <see cref="AddAsync"/> answers.</summary>
    public DeviceAutoAddResult AddResult { get; set; } = DeviceAutoAddResult.NotAxis;

    /// <summary>The ids <see cref="RemoveAsync"/> removed, in order.</summary>
    public IReadOnlyList<Guid> Removed => [.. _removed];

    /// <summary>When set, <see cref="RemoveAsync"/> fails with it.</summary>
    public Exception? RemoveFailure { get; set; }

    /// <inheritdoc />
    public Task<DeviceAutoAddOutcome> AddAsync(string address, string expectedSerial, string source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new DeviceAutoAddOutcome(AddResult, null, AddResult.ToString()));
    }

    /// <inheritdoc />
    public Task<DeviceFollowResult> FollowAsync(string serial, string address, string source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(DeviceFollowResult.NotManaged);
    }

    /// <inheritdoc />
    public Task<bool> RemoveAsync(Guid deviceId, string source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (RemoveFailure is { } failure)
        {
            throw failure;
        }

        var removed = true;
        if (_core is not null)
        {
            lock (_core.DeviceList)
            {
                removed = _core.DeviceList.RemoveAll(d => d.Id == deviceId) > 0;
            }
        }

        if (removed)
        {
            _removed.Enqueue(deviceId);
        }

        return Task.FromResult(removed);
    }
}
