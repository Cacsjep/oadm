using System.Globalization;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Oadm.SiteNode.AdminChannel;
using Oadm.SiteNode.Config;
using Oadm.SiteNode.Devices;
using Oadm.SiteNode.Discovery;
using Oadm.SiteNode.Identity;
using Oadm.SiteNode.Links;
using Oadm.SiteNode.Logging;
using Oadm.SiteNode.Networks;
using Oadm.SiteNode.Relays;
using Oadm.SiteNode.Service;
using Oadm.SiteNode.State;
using Oadm.SiteNode.Feed;
using Oadm.Sites.Transport;

using Serilog;
using Serilog.Events;

namespace Oadm.SiteNode;

/// <summary>
/// The node's host: Kestrel serves <c>SiteNodeService</c> only on links (connections the node opened to the server and put
/// through TLS itself; no socket endpoint of its own: the node never listens), plus the outbound connector, the binding
/// clock and the local admin channel. Windows service "OADM Site Node" (OadmSiteNode) or
/// systemd (Type=notify); both are no-ops on a console.
/// </summary>
public static class NodeHost
{
    public const string WindowsServiceName = "OadmSiteNode";

    /// <summary>HTTP/2 streams per link (src/Oadm.SiteNode/README.md, "Links").</summary>
    public const int MaxStreamsPerLink = 4096;

    private const int StreamWindow = 1024 * 1024;

    public static WebApplication Build(NodeOptions options, string[]? args = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        Directory.CreateDirectory(options.DataDirectory);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = args ?? [],
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        if (options.UseSerilog)
        {
            var logs = Path.Combine(options.DataDirectory, "logs");
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                .MinimumLevel.Override("Grpc", LogEventLevel.Warning)
                .WriteTo.Console(formatProvider: CultureInfo.InvariantCulture)
                .WriteTo.File(Path.Combine(logs, "site-node-.log"), formatProvider: CultureInfo.InvariantCulture, rollingInterval: RollingInterval.Day, fileSizeLimitBytes: 20 * 1024 * 1024,
                    rollOnFileSizeLimit: true, retainedFileCountLimit: 30, retainedFileTimeLimit: TimeSpan.FromDays(14))
                .CreateLogger();
            builder.Services.AddSerilog();
        }

        builder.Services.AddWindowsService(o => o.ServiceName = WindowsServiceName);
        builder.Services.AddSystemd();
        // A part that fails stops the node with a non-zero exit code, so the service manager restarts it
        // (systemd Restart=on-failure, the SCM's recovery with "actions for stops with errors").
        builder.Services.Configure<HostOptions>(o => o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.StopHost);
        builder.Services.AddSingleton<NodeFailure>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<NodeFailure>());

        var listener = new AcceptedStreamListener();
        builder.Services.AddSingleton<IConnectionListenerFactory>(listener);
        builder.Services.AddSingleton(listener);
        builder.Services.AddGrpc(o =>
        {
            o.MaxReceiveMessageSize = 16 * 1024 * 1024;
            o.EnableDetailedErrors = false;
        });
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.Http2.MaxStreamsPerConnection = MaxStreamsPerLink;
            // A device that takes its data slowly leaves up to one stream window unread. The connection window holds that for the
            // most uploads the server's setting allows (256), twice: Kestrel gives window back only once half of it was used.
            k.Limits.Http2.InitialConnectionWindowSize = ((2 * 256) + 16) * StreamWindow;
            k.Limits.Http2.InitialStreamWindowSize = StreamWindow;
            k.Limits.Http2.KeepAlivePingDelay = TimeSpan.FromSeconds(15);
            k.Limits.Http2.KeepAlivePingTimeout = TimeSpan.FromSeconds(30);
            // Links stay open as long as both sides answer the HTTP/2 pings: an idle worker link or a node waiting to be
            // bound must not be dropped every 130 s (Kestrel's default).
            // Not Timeout.InfiniteTimeSpan: Kestrel adds the ticks to a timestamp, and -1 ms closed idle links after the
            // next heartbeat (about a second).
            k.Limits.KeepAliveTimeout = KeepAliveTimeout;
            k.Limits.MinRequestBodyDataRate = null;
            k.Limits.MinResponseDataRate = null;
            k.Listen(new AcceptedStreamEndPoint(), l =>
            {
                l.Protocols = HttpProtocols.Http2;
                // Every call finds its link (server certificate, address) through this feature.
                l.Use(next => context =>
                {
                    if (context.RemoteEndPoint is LinkEndPoint endpoint)
                        context.Features.Set(endpoint.Link);
                    return next(context);
                });
            });
        });

        AddNode(builder.Services, options);
        var app = builder.Build();
        app.Use(LinkLimits(app.Services.GetRequiredService<BindingState>()));
        app.MapGrpcService<SiteNodeGrpcService>();
        return app;
    }

    /// <summary>
    /// Runs the node until <paramref name="ct"/> or a stop (Ctrl+C, the service manager) and returns the exit code: 1 when a
    /// part failed (so systemd or the SCM restarts the node), else 0. The host is disposed at the end.
    /// </summary>
    public static async Task<int> RunAsync(WebApplication app, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        // Resolved before the run: RunAsync disposes the host and its services when it returns.
        var failure = app.Services.GetRequiredService<NodeFailure>();
        await ((IHost)app).RunAsync(ct).ConfigureAwait(false);
        return failure.Failed ? 1 : 0;
    }

    /// <summary>Kestrel's keep-alive timeout on links: in effect none (ten years); the HTTP/2 pings decide.</summary>
    public static readonly TimeSpan KeepAliveTimeout = TimeSpan.FromDays(3650);

    /// <summary>What a link that is not the bound server's may send in one call (Hello, PairStart and Bind are a few KB).</summary>
    public const int UnboundRequestBytes = 64 * 1024;

    /// <summary>
    /// A caller that is not the bound server may send at most <see cref="UnboundRequestBytes"/> per call (gRPC lifts
    /// Kestrel's body limit, so the body stream is limited here).
    /// </summary>
    internal static Func<HttpContext, RequestDelegate, Task> LinkLimits(BindingState binding) => (context, next) =>
    {
        if (context.Features.Get<SiteLink>() is { } link && !binding.IsBoundTo(link.ServerFingerprintHex))
            context.Request.Body = new LimitedReadStream(context.Request.Body, UnboundRequestBytes);

        return next(context);
    };

    /// <summary>The node's services (shared by the host and tests that build parts of it).</summary>
    public static void AddNode(IServiceCollection services, NodeOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        services.AddSingleton(options);
        services.AddSingleton(options.Time);
        services.AddSingleton(sp => new NodeStore(options.DataDirectory, sp.GetRequiredService<ILogger<NodeStore>>()));
        services.AddSingleton(_ => new NodeIdentity(options.DataDirectory, options.HostName));
        services.AddSingleton(sp => new BindingState(sp.GetRequiredService<NodeStore>(), sp.GetRequiredService<NodeIdentity>(), options.Time, options.HostName));
        services.AddSingleton<PortPolicy>();
        services.AddSingleton<INetworkCards>(_ => options.NetworkCards ?? new SystemNetworkCards(options.Time));
        services.AddSingleton(sp => new NetworkScope(sp.GetRequiredService<NodeStore>(), sp.GetRequiredService<INetworkCards>(), options.AllowLoopbackDevices));
        services.AddSingleton(options.Connector ?? SystemDeviceConnector.Instance);
        services.AddSingleton(options.Dns ?? SystemNodeDns.Instance);
        services.AddSingleton(options.Pinger ?? SystemPinger.Instance);
        services.AddSingleton(_ => new ConnectionLog(Path.Combine(options.DataDirectory, "logs"), options.Time));
        services.AddSingleton(sp => new Dialer(
            sp.GetRequiredService<PortPolicy>(), sp.GetRequiredService<NetworkScope>(), sp.GetRequiredService<IDeviceConnector>(),
            sp.GetRequiredService<INodeDns>(), sp.GetRequiredService<ConnectionLog>(), options.Time, options.Limits));
        services.AddSingleton(sp => new RelayHost(sp.GetRequiredService<NodeStore>(), sp.GetRequiredService<PortPolicy>(),
            sp.GetRequiredService<NetworkScope>(), sp.GetRequiredService<ConnectionLog>(), options.Time));
        services.AddSingleton<ConnectionState>();
        services.AddSingleton(_ => new ResetNotice(options.Time, options.ResetWaitLimit));
        services.AddSingleton<LinkRegistry>();
        services.AddSingleton<NodeStatusFeed>();
        services.AddSingleton<IAxisBrowser>(sp => options.Browser ?? new AxisBrowser(sp.GetRequiredService<NetworkScope>(), options.Time));
        services.AddSingleton(sp => new RangeScanner(sp.GetRequiredService<PortPolicy>(), sp.GetRequiredService<NetworkScope>(),
            sp.GetRequiredService<Dialer>(), sp.GetRequiredService<ConnectionLog>()));
        services.AddSingleton<AdminHandler>();
        services.AddSingleton<OutboundConnector>();
        services.AddHostedService(sp => sp.GetRequiredService<OutboundConnector>());
        services.AddHostedService<BindingClock>();
        services.AddHostedService<CardWatcher>();
        services.AddHostedService<AdminChannelHost>();
        services.AddHostedService<ResetWatcher>();
    }
}

/// <summary>After Reset every link closes (they carry the old identity); the outbound connector connects again with the new one.</summary>
internal sealed class ResetWatcher(BindingState binding, LinkRegistry links) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        binding.IdentityReset += links.CloseAll;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        binding.IdentityReset -= links.CloseAll;
        links.CloseAll();
        return Task.CompletedTask;
    }
}
