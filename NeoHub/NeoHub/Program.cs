using DSC.TLink;
using DSC.TLink.ITv2;
using NeoHub.Components;
using NeoHub.Services;
using NeoHub.Services.Settings;
using NeoHub.Services.Diagnostics;
using NeoHub.Api.WebSocket;
using NeoHub.Services.PanelConfiguration;
using NeoHub.Services.DLSProNet;
using NeoHub.Services.DLSProNet.Catalog;
using NeoHub.Services.DLSProNet.Standalone;
using MudBlazor.Services;

namespace NeoHub
{
    public class Program
    {
        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);

            // Migrate legacy settings format if needed (safe to remove once all deployments are migrated)
            SettingsMigration.MigrateIfNeeded(builder.Environment.ContentRootPath);

            // Load user settings from persist folder (overrides appsettings.json).
            // Path respects NEOHUB_PERSIST_PATH env var (used by HA addon to point to addon_config).
            builder.Configuration.AddJsonFile(
                SettingsPersistenceService.GetSettingsFilePath(builder.Environment.ContentRootPath),
                optional: true, 
                reloadOnChange: true);

            // Register settings
            builder.Services.Configure<PanelConnectionsSettings>(
                builder.Configuration.GetSection(PanelConnectionsSettings.SectionName));
            builder.Services.Configure<DiagnosticsSettings>(
                builder.Configuration.GetSection(DiagnosticsSettings.SectionName));
            builder.Services.Configure<ApplicationSettings>(
                builder.Configuration.GetSection(ApplicationSettings.SectionName));

            // Register settings services
            builder.Services.AddSingleton<ISettingsDiscoveryService, SettingsDiscoveryService>();
            builder.Services.AddSingleton<ISettingsPersistenceService, SettingsPersistenceService>();

            // Diagnostics log service (must be before logging configuration)
            builder.Services.AddSingleton<IDiagnosticsLogService, DiagnosticsLogService>();

            // Add custom logging provider
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole();
            builder.Logging.AddDebug();
            builder.Logging.Services.AddSingleton<ILoggerProvider, DiagnosticsLoggerProvider>();

            // Allow Trace-level logs to reach the DiagnosticsLoggerProvider.
            // The provider does its own filtering via DiagnosticsSettings.MinimumLogLevel.
            // Without this, the framework's default "Information" floor discards Trace/Debug
            // before they ever reach the provider.
            builder.Logging.AddFilter<DiagnosticsLoggerProvider>(null, LogLevel.Trace);

            // HttpContextAccessor for Home Assistant ingress path base
            builder.Services.AddHttpContextAccessor();

            // Add Blazor services
            builder.Services.AddRazorComponents()
                .AddInteractiveServerComponents();

            // MediatR
            builder.Services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblies(
                typeof(Program).Assembly,
                typeof(StartupExtensions).Assembly));

            // Application services
            builder.Services.AddSingleton<IPanelStateService, PanelStateService>();
            builder.Services.AddSingleton<IPanelCommandService, PanelCommandService>();
            builder.Services.AddSingleton<IPanelUserService, PanelUserService>();
            builder.Services.AddSingleton<IPanelUserListFileService, PanelUserListFileService>();
            builder.Services.AddSingleton<IPanelConfigurationService, PanelConfigurationService>();
            builder.Services.AddSingleton<IPanelConfigFileService, PanelConfigFileService>();
            builder.Services.AddSingleton<IPanelAccessCodeService, PanelAccessCodeService>();
            builder.Services.AddSingleton<ISessionMonitor, SessionMonitor>();
            builder.Services.AddSingleton<IConnectionSettingsProvider, ConnectionSettingsProvider>();

            // DLSProNet data roots. CatalogPath holds the shipped, non-copyrighted structural naming
            // under Catalogs/Dls; ArchivesPath points at the user's live DLS install (optional — unset
            // once the user has imported, so NeoHub runs standalone from its own snapshot store).
            var catalogDirectory = builder.Configuration.GetValue<string?>("DLSProNet:CatalogPath")
                ?? Path.Combine(builder.Environment.ContentRootPath, "Catalogs");
            var dlsArchivesPath = builder.Configuration.GetValue<string?>("DLSProNet:ArchivesPath");

            // DLSProNet structural naming: maps an OptionId's numeric category/type ids to their
            // (bundled, functional) enum names, so options read as "Partition 1 · Label" rather
            // than "C10 / T4". Tables live under Catalogs/Dls.
            builder.Services.AddSingleton<IDlsOptionNaming>(sp =>
                DlsOptionNaming.Load(
                    Path.Combine(catalogDirectory, "Dls"),
                    sp.GetRequiredService<ILogger<DlsOptionNaming>>()));

            // DLSProNet device archive index + display labels. Each seam has two sources behind it:
            // the LIVE DLS install (keyed "live" — reads the user's own .com.vin/.sec.bin archives and
            // the SQLite label database, copyrighted, read-only) and NeoHub's own imported snapshots
            // (keyed "snapshot"). The composite the app binds to serves snapshots once an "import from
            // DLS" has run and the live install otherwise, re-checked per call — so importing makes
            // NeoHub standalone with no restart and no DLS dependency. Imported snapshots live in the
            // user data directory and are never shipped. LabelLanguageId (an fldALanguageID) selects
            // translated phrases; omit it to use the base (English) phrases.
            var labelDbPath = builder.Configuration.GetValue<string?>("DLSProNet:LabelDbPath");
            var labelLanguageId = builder.Configuration.GetValue<int?>("DLSProNet:LabelLanguageId");
            var snapshotDir = Path.Combine(
                SettingsPersistenceService.GetPersistPath(builder.Environment.ContentRootPath), "dls-import");
            builder.Services.AddSingleton(new SnapshotStore(snapshotDir));

            builder.Services.AddKeyedSingleton<IDlsArchiveIndex>("live", (sp, _) =>
                new DlsArchiveIndex(dlsArchivesPath, sp.GetRequiredService<ILogger<DlsArchiveIndex>>()));
            builder.Services.AddKeyedSingleton<IDlsArchiveIndex>("snapshot", (sp, _) =>
                new SnapshotArchiveIndex(sp.GetRequiredService<SnapshotStore>()));
            builder.Services.AddSingleton<IDlsArchiveIndex>(sp => new CompositeArchiveIndex(
                sp.GetRequiredService<SnapshotStore>(),
                sp.GetRequiredKeyedService<IDlsArchiveIndex>("snapshot"),
                sp.GetRequiredKeyedService<IDlsArchiveIndex>("live")));

            builder.Services.AddKeyedSingleton<IDlsLabelSource>("live", (sp, _) =>
                DlsSqliteLabelSource.Create(labelDbPath, labelLanguageId,
                    sp.GetRequiredService<ILogger<DlsSqliteLabelSource>>()));
            builder.Services.AddKeyedSingleton<IDlsLabelSource>("snapshot", (sp, _) =>
                new SnapshotLabelSource(sp.GetRequiredService<SnapshotStore>()));
            builder.Services.AddSingleton<IDlsLabelSource>(sp => new CompositeLabelSource(
                sp.GetRequiredService<SnapshotStore>(),
                sp.GetRequiredKeyedService<IDlsLabelSource>("snapshot"),
                sp.GetRequiredKeyedService<IDlsLabelSource>("live")));

            // "Import from DLS": reads the LIVE sources and writes NeoHub-native snapshots so the app
            // can run standalone afterward.
            builder.Services.AddSingleton<IDlsImporter>(sp => new DlsSnapshotImporter(
                sp.GetRequiredKeyedService<IDlsArchiveIndex>("live"),
                sp.GetRequiredKeyedService<IDlsLabelSource>("live"),
                sp.GetRequiredService<SnapshotStore>(),
                sp.GetRequiredService<ILogger<DlsSnapshotImporter>>()));

            // WebSocket API
            builder.Services.AddSingleton<PanelWebSocketHandler>();

            // TLink infrastructure
            var listenPort = builder.Configuration.GetValue(
                $"{ApplicationSettings.SectionName}:{nameof(ApplicationSettings.ListenPort)}",
                ConnectionSettings.DefaultListenPort);
            builder.UseITv2(listenPort);

            // Configure Kestrel — web UI ports
            builder.WebHost.ConfigureKestrel((context, options) =>
            {
                var httpPort = context.Configuration.GetValue("HttpPort", 8080);
                var httpsPort = context.Configuration.GetValue("HttpsPort", 8443);
                var enableHttps = context.Configuration.GetValue("EnableHttps", false);

                options.ListenAnyIP(httpPort);

                if (enableHttps)
                {
                    options.ListenAnyIP(httpsPort, listenOptions => listenOptions.UseHttps());
                }
            });

            // Add MudBlazor services
            builder.Services.AddMudServices();

            var app = builder.Build();

            var logger = app.Services.GetRequiredService<ILogger<Program>>();
            logger.LogInformation("NeoHub build {buildNumber} GitHub hash {hash} build datetime UTC {buildDateTime}", BuildInfo.BuildNumber, BuildInfo.GitCommit,  BuildInfo.BuildTimeUtc);
            // Force initialization
            app.Services.GetRequiredService<ISettingsDiscoveryService>();

            app.UseWebSockets();

            // HA ingress support: set PathBase from X-Ingress-Path header
            app.Use(async (context, next) =>
            {
                var ingressPath = context.Request.Headers["X-Ingress-Path"].FirstOrDefault();
                if (!string.IsNullOrEmpty(ingressPath))
                {
                    context.Request.PathBase = ingressPath;
                }
                await next();
            });

            if (!app.Environment.IsDevelopment())
            {
                app.UseExceptionHandler("/Error");
                app.UseHsts();
            }

            app.UseHttpsRedirection();
            app.UseStaticFiles();
            app.UseAntiforgery();

            app.Map("/api/ws", async context =>
            {
                var handler = context.RequestServices.GetRequiredService<PanelWebSocketHandler>();
                await handler.HandleConnectionAsync(context);
            });

            app.MapRazorComponents<App>()
                .AddInteractiveServerRenderMode();

            app.Run();
        }
    }
}
