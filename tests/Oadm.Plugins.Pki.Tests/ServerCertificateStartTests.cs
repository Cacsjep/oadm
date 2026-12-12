using Oadm.Plugins.Est;
using Oadm.Plugins.Est.Serving;
using Oadm.Plugins.Pki.Policies;
using Oadm.Sdk.Plugins;
using Oadm.Sdk.Testing;

namespace Oadm.Plugins.Pki.Tests;

/// <summary>
/// The shared "802.1X and EST server" certificate at the start (docs/spec/pki.md "Server certificates"): made only once both
/// server plugins told their names, never while a server is turned on (its own start makes it with its names).
/// </summary>
public sealed class ServerCertificateStartTests
{
    [Fact]
    public async Task The_start_makes_the_shared_certificate_only_after_both_server_plugins_with_their_names()
    {
        var core = new FakeCoreContext { Secrets = TestSecrets.Create() };
        await using var plugin = new PkiPlugin(PkiHarness.Options(new FakeTrustStore()));
        await plugin.StartAsync(core, CancellationToken.None);
        await plugin.Service!.Background;
        var service = plugin.Service;
        var store = service.Policies;
        Assert.False(PkiPlugin.MakesServerCertificates(service)); // the server plugins have not told their names yet

        // The EST server plugin (its server off) hands the site nodes' addresses the cameras were given.
        var est = new FakeCoreContext();
        est.FakeServices.Offer(store);
        await est.Settings.SetAsync(EstStore.SitesKey, EstJson.Serialize(new Dictionary<Guid, List<string>> { [Guid.NewGuid()] = ["10.9.8.7"] }), CancellationToken.None);
        await EstPlugin.FollowPoliciesAsync(est, CancellationToken.None);
        Assert.Equal(["10.9.8.7"], store.EstServerNames!());
        store.ServerPluginStarted(PolicyKinds.EstServer, () => false);
        Assert.False(PkiPlugin.MakesServerCertificates(service));

        // The 802.1X server is turned on: its start makes the certificate with its names (and takes over the one it kept).
        var radiusOn = true;
        store.ServerPluginStarted(PolicyKinds.Dot1xServer, () => radiusOn);
        Assert.False(PkiPlugin.MakesServerCertificates(service));
        Assert.Null(store.EstServerPolicy!.CertificateId);

        // Both off: made now, with the EST server's names.
        radiusOn = false;
        store.ServerPluginStarted(PolicyKinds.Dot1xServer, () => radiusOn);
        Assert.True(PkiPlugin.MakesServerCertificates(service));
        await Eventually.TrueAsync(() => store.EstServerPolicy!.CertificateId is not null, "the shared certificate");
        var material = service.ServerCertificateOf(PolicyKinds.EstServer).Material!;
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(material.Pkcs8);
        Assert.Contains("10.9.8.7", material.Names);
    }

    [Fact]
    public async Task Server_plugins_that_start_before_the_first_start_CA_exists_still_get_the_shared_certificate()
    {
        // The first start makes the root CA in the background; the 802.1X and EST server plugins usually start before it exists.
        using var secrets = new HeldCaKey(TestSecrets.Create());
        var core = new FakeCoreContext { Secrets = secrets };
        await using var plugin = new PkiPlugin(PkiHarness.Options(new FakeTrustStore()));
        await plugin.StartAsync(core, CancellationToken.None);
        var service = plugin.Service!;
        await secrets.Reached.WaitAsync(TimeSpan.FromSeconds(30)); // the CA is made and waits for its key to be stored
        var store = service.Policies;
        var made = SharedCertificateAsync(store);

        store.ServerPluginStarted(PolicyKinds.EstServer, () => false);
        store.ServerPluginStarted(PolicyKinds.Dot1xServer, () => false);
        Assert.True(PkiPlugin.MakesServerCertificates(service));
        Assert.False(service.Background.IsCompleted); // no CA can issue yet

        // Time for the start's background attempt to look for a CA before there is one (without waiting for the CA it gave up
        // here for good, the CI failure); with the wait the result does not depend on this pause.
        await Task.Delay(500);
        secrets.Release();
        await service.Background;
        await made.WaitAsync(TimeSpan.FromSeconds(30)); // a guard only: the certificate follows the CA, no retry needed
        var material = service.ServerCertificateOf(PolicyKinds.EstServer).Material!;
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(material.Pkcs8);
    }

    /// <summary>Completes once the EST server policy shows a certificate (the policy store's Changed, no polling).</summary>
    private static Task SharedCertificateAsync(PolicyStore store)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check(object? sender, EventArgs e)
        {
            if (store.EstServerPolicy?.CertificateId is not null)
            {
                store.Changed -= Check;
                done.TrySetResult();
            }
        }

        store.Changed += Check;
        Check(null, EventArgs.Empty);
        return done.Task;
    }

    /// <summary>Holds the storing of the first-start CA's key (its purpose "pki:ca:...") until <see cref="Release"/>.</summary>
    private sealed class HeldCaKey(ISecretProtector inner) : ISecretProtector, IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Reached => _reached.Task;

        public void Release() => _release.Set();

        public string Protect(string plaintext, string purpose)
        {
            if (purpose.StartsWith("pki:ca:", StringComparison.Ordinal))
            {
                _reached.TrySetResult();
                _release.Wait(TimeSpan.FromSeconds(60));
            }

            return inner.Protect(plaintext, purpose);
        }

        public string Unprotect(string protectedValue, string purpose) => inner.Unprotect(protectedValue, purpose);

        public void Dispose() => _release.Dispose();
    }
}
