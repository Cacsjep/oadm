using Oadm.Sdk.Plugins;

namespace Oadm.Plugins.AppManagement.Loans;

/// <summary>
/// The page methods of the loan tabs (docs/spec/development-center.md): the products (kept 60 s per user in server memory),
/// the caller's loans with what the watch knows (camera in OADM, Developer Mode), Loan (one request per product), Return and
/// Copy password. Every call goes to Axis with the caller's own MyAxis sign-in through the host (<see cref="ICallContext.AxisLoans"/>);
/// the session never reaches the plugin. Each user sees and returns only their own loans.
/// </summary>
public sealed class LoanService
{
    private readonly LoanWatch _watch;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, DateTimeOffset> _asked = new(StringComparer.OrdinalIgnoreCase); // the last Axis read of a page per user
    private readonly Dictionary<string, (DateTimeOffset At, IReadOnlyList<AxisLoanProduct> Products)> _products = new(StringComparer.OrdinalIgnoreCase);

    public LoanService(LoanWatch watch, TimeProvider? time = null)
    {
        _watch = watch ?? throw new ArgumentNullException(nameof(watch));
        _time = time ?? TimeProvider.System;
    }

    public LoanWatch Watch => _watch;

    /// <summary>The products of the Virtual Loan Tool, from memory when read within 60 s (Refresh reads again).</summary>
    public async Task<LoanProductsReply> ProductsAsync(ICallContext caller, LoanProductsRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        var now = _time.GetUtcNow();
        if (Refusal(caller) is { } refusal)
        {
            return new LoanProductsReply { Message = refusal.Message, NeedsSignIn = refusal.SignIn };
        }

        lock (_products)
        {
            if (!request.Refresh && _products.TryGetValue(caller.UserName, out var kept) && now - kept.At < LoanInfo.ProductCache)
            {
                return new LoanProductsReply { Products = kept.Products, ReadUtc = kept.At };
            }
        }

        try
        {
            var products = await caller.AxisLoans!.ProductsAsync(ct).ConfigureAwait(false);
            lock (_products)
            {
                _products[caller.UserName] = (now, products);
            }

            return new LoanProductsReply { Products = products, ReadUtc = now };
        }
        catch (AxisServiceException ex)
        {
            return new LoanProductsReply { Message = ex.Message, NeedsSignIn = ex.SignInExpired };
        }
    }

    /// <summary>The products as last read for the caller, without asking Axis (the Loan check); null when none are kept.</summary>
    public IReadOnlyList<AxisLoanProduct>? KeptProducts(ICallContext caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        lock (_products)
        {
            return _products.TryGetValue(caller.UserName, out var kept) ? kept.Products : null;
        }
    }

    /// <summary>
    /// The caller's loans with the watch's facts. Axis is asked only when no list of the caller is kept yet or on
    /// <paramref name="refresh"/>, and at most once per <see cref="LoanInfo.RefreshLimit"/> per user (decision 2026-12-12);
    /// otherwise the last list (the watch keeps it up to date). With <paramref name="remember"/> the watch takes a new list
    /// (it follows the caller while a loan is not ended and adds a ready camera). A tool's preview passes false.
    /// </summary>
    public Task<LoansReply> LoansAsync(ICallContext caller, CancellationToken ct) => LoansAsync(caller, remember: true, refresh: false, ct);

    /// <inheritdoc cref="LoansAsync(ICallContext, CancellationToken)"/>
    public async Task<LoansReply> LoansAsync(ICallContext caller, bool remember, bool refresh, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (Refusal(caller) is { } refusal)
        {
            return new LoansReply { Message = refusal.Message, NeedsSignIn = refusal.SignIn, Loans = RowsOfWatch(caller) };
        }

        var now = _time.GetUtcNow();
        var kept = _watch.KeptList(caller.UserName);
        bool ask;
        lock (_asked)
        {
            // No list yet: Axis once (the watch keeps it, also without open loans). Refresh: at most once a minute.
            ask = kept is null
                || (refresh && (!_asked.TryGetValue(caller.UserName, out var last) || now - last >= LoanInfo.RefreshLimit));
            if (ask)
            {
                _asked[caller.UserName] = now;
            }
        }

        IReadOnlyList<AxisLoan> loans;
        if (!ask)
        {
            loans = kept!.Value.Loans;
        }
        else
        {
            try
            {
                loans = await caller.AxisLoans!.LoansAsync(ct).ConfigureAwait(false);
            }
            catch (AxisServiceException ex)
            {
                return new LoansReply { Message = ex.Message, NeedsSignIn = ex.SignInExpired, Loans = RowsOfWatch(caller) };
            }

            if (remember)
            {
                await _watch.RememberAsync(caller, loans, ct).ConfigureAwait(false);
            }
        }

        return new LoansReply { Loans = [.. loans.OrderBy(l => l.Start).Select(l => RowOf(caller.UserName, l))] };
    }

    /// <summary>The field errors of a Loan request against the kept products (versions offered); empty when it can be sent.</summary>
    public IReadOnlyDictionary<string, string> Check(ICallContext caller, LoanCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        var errors = new Dictionary<string, string>(LoanChecks.Errors(request, _time.GetUtcNow()), StringComparer.Ordinal);
        if (!errors.ContainsKey(LoanChecks.Products) && KeptProducts(caller) is { } products)
        {
            var byId = products.ToDictionary(p => p.Id);
            foreach (var item in request.Items)
            {
                if (!byId.TryGetValue(item.ProductId, out var product))
                {
                    errors[LoanChecks.Products] = LoanTexts.ProductGone;
                    break;
                }

                if (product.AxisOsVersions.Count > 0 && !product.AxisOsVersions.Contains(item.AxisOs.Trim(), StringComparer.Ordinal))
                {
                    errors[LoanChecks.Products] = LoanTexts.ChooseAxisOs;
                    break;
                }
            }
        }

        return errors;
    }

    /// <summary>Loans the products, one request each; a refusal stays with its product. Checked first (nothing sent on an error).</summary>
    public async Task<LoanCreateReply> CreateAsync(ICallContext caller, LoanCreateRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        if (Refusal(caller) is { } refusal)
        {
            throw new InvalidOperationException(refusal.Message);
        }

        var errors = Check(caller, request);
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", errors.Values.Distinct(StringComparer.Ordinal)));
        }

        var loans = caller.AxisLoans!;
        var results = new List<LoanCreateResult>();
        foreach (var one in LoanChecks.Requests(request, _time.GetUtcNow()))
        {
            try
            {
                var loan = await loans.CreateAsync(one, ct).ConfigureAwait(false);
                results.Add(new LoanCreateResult { ProductId = one.ProductId, LoanId = loan.Id });
            }
            catch (AxisServiceException ex)
            {
                results.Add(new LoanCreateResult { ProductId = one.ProductId, Error = ex.Message });
                if (ex.SignInExpired)
                {
                    break;
                }
            }
        }

        lock (_products)
        {
            _products.Remove(caller.UserName); // the loaned products are no longer offered
        }

        if (results.Any(r => r.LoanId is not null))
        {
            if (!request.DeveloperMode)
            {
                // Only AXIS OS 13 loans get Off; older ones stay Not available.
                var thirteen = request.Items.Where(i => DeveloperMode.IsAvailableOn(i.AxisOs)).Select(i => i.ProductId).ToHashSet();
                _watch.WithoutDeveloperMode(caller.UserName, results.Where(r => r.LoanId is not null && thirteen.Contains(r.ProductId)).Select(r => r.LoanId!.Value));
            }

            try
            {
                await _watch.RememberAsync(caller, await loans.LoansAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            }
            catch (AxisServiceException)
            {
                // the watch learns of the loans at the next read of the page
            }
        }

        return new LoanCreateReply { Results = results };
    }

    /// <summary>Returns a loan of the caller; its camera leaves OADM when the plugin added it.</summary>
    public async Task ReturnAsync(ICallContext caller, LoanIdRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        if (Refusal(caller) is { } refusal)
        {
            throw new InvalidOperationException(refusal.Message);
        }

        await caller.AxisLoans!.ReturnAsync(request.LoanId, ct).ConfigureAwait(false);
        await _watch.ReturnedAsync(caller.UserName, request.LoanId, ct).ConfigureAwait(false);
    }

    /// <summary>The password of a loan of the caller, for Copy password (audited by the host, never stored or logged here).</summary>
    public static async Task<LoanPasswordReply> PasswordAsync(ICallContext caller, LoanIdRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        if (Refusal(caller) is { } refusal)
        {
            throw new InvalidOperationException(refusal.Message);
        }

        return new LoanPasswordReply { Password = await caller.AxisLoans!.PasswordAsync(request.LoanId, ct).ConfigureAwait(false) };
    }

    /// <summary>A row of My loans: the loan and what the watch knows of its camera.</summary>
    public LoanRow RowOf(string userName, AxisLoan loan)
    {
        ArgumentNullException.ThrowIfNull(loan);
        var watched = _watch.Find(userName, loan.Id);
        var ready = loan.Status == AxisLoanStatus.Active && !LoanTexts.IsEnded(loan.Status, loan.End, _time.GetUtcNow());
        var state = !DeveloperMode.IsAvailableOn(loan.AxisOs) ? DeveloperModeState.NotAvailable
            : watched?.DeveloperMode is { } known && known != DeveloperModeState.None ? known
            : ready && watched is { Owned: true } ? DeveloperModeState.TurningOn // only a camera the plugin added gets the task
            : DeveloperModeState.None;
        return new LoanRow
        {
            Id = loan.Id,
            ProductId = loan.ProductId,
            Model = LoanTexts.Model(loan.Model),
            Type = loan.Type,
            ImageUrl = loan.ImageUrl,
            AxisOs = loan.AxisOs,
            Status = loan.Status,
            Start = loan.Start,
            End = loan.End,
            Address = loan.HttpsPort > 0 ? $"{loan.Host}:{loan.HttpsPort.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : loan.Host,
            UserName = loan.UserName,
            DeviceId = watched?.DeviceId,
            DeveloperMode = state,
            DeveloperModeMessage = state == DeveloperModeState.Failed ? watched?.DeveloperModeMessage : null,
        };
    }

    /// <summary>The loans the watch follows for the caller (shown with the sign-in message when Axis cannot be asked).</summary>
    private IReadOnlyList<LoanRow> RowsOfWatch(ICallContext caller) =>
    [
        .. _watch.Users.Where(u => string.Equals(u.UserName, caller.UserName, StringComparison.OrdinalIgnoreCase))
            .SelectMany(u => u.Loans)
            .Select(l => new LoanRow
            {
                Id = l.LoanId,
                Model = l.Model,
                AxisOs = l.AxisOs,
                Status = l.Status,
                Start = l.Start,
                End = l.End,
                DeviceId = l.DeviceId,
                DeveloperMode = l.DeveloperMode,
                DeveloperModeMessage = l.DeveloperModeMessage,
            }),
    ];

    private static (string Message, bool SignIn)? Refusal(ICallContext caller) => caller.AxisLoans switch
    {
        null => (AxisServiceTexts.NotSupported, false),
        { HasSession: false } => (AxisServiceTexts.SignIn, true),
        _ => null,
    };
}
