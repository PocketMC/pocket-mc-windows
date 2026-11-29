using System.Linq;
using PocketMC.Infrastructure.Tunnel.VoxelPort;
using PocketMC.Infrastructure.Configuration;
using PocketMC.Desktop.Features.Instances.ImportExport;
using PocketMC.Desktop.Features.Settings;
using PocketMC.Desktop.Features.Setup;
using PocketMC.Desktop.Core.Interfaces;
using PocketMC.Desktop.Infrastructure;
using PocketMC.Desktop.Features.Shell;
using PocketMC.Infrastructure.WhatsNew;
using PocketMC.Infrastructure.News;
using PocketMC.Desktop.Features.News;
using System;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using PocketMC.Application.Interfaces;
using PocketMC.Desktop.Features.Dashboard;
using PocketMC.Desktop.Features.Console;
using PocketMC.Desktop.Features.InstanceCreation;
using PocketMC.Infrastructure.Java;
using PocketMC.Desktop.Features.Players;
using PocketMC.Application.Services.Players;
using PocketMC.Infrastructure.Players;
using PocketMC.Infrastructure.Telemetry;
using PocketMC.Application.Services.Shell;
using PocketMC.Application.Services.Setup;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Infrastructure.Tunnel;
using PocketMC.Desktop.Features.Tunnel;
using PocketMC.Infrastructure.Marketplace;
using PocketMC.Application.Services.Mods;
using PocketMC.Infrastructure;
using PocketMC.Domain.Storage;
using PocketMC.Infrastructure.Instances;
using PocketMC.Infrastructure.OS;
using PocketMC.Infrastructure.Http;
using PocketMC.Infrastructure.Power;
using PocketMC.Domain.Models;
using PocketMC.Desktop.Features.Marketplace;

namespace PocketMC.Desktop.Composition
{
    public static class ServiceCollectionExtensions
    {
        public static void SetDefaultUserAgent(HttpClient client)
        {
            client.DefaultRequestHeaders.Add("User-Agent", "PocketMC-Desktop/1.0");
        }

        public static IServiceCollection AddCoreInfrastructure(this IServiceCollection services)
        {
            services.AddTransient<PocketMC.Infrastructure.Http.LoggingHttpMessageHandler>();

            services.AddSingleton<Action<Exception>>(provider => ex =>
            {
                provider.GetRequiredService<ILogger<App>>().LogError(ex, "AsyncCommand failed");
            });

            services.AddSingleton<IDialogService, WpfDialogService>();
            services.AddSingleton<IAppDispatcher, WpfAppDispatcher>();
            services.AddSingleton<IFileSystem, PhysicalFileSystem>();
            services.AddSingleton<IAssetProvider, WpfAssetProvider>();
            services.AddSingleton<IAppNavigationService, AppNavigationService>();
            services.TryAddSingleton<AppStartupOptions>(AppStartupOptions.NormalLaunch);
            services.AddSingleton<SettingsManager>();
            services.AddSingleton<SettingsBackupService>();
            services.AddSingleton<ITelemetryService, TelemetryService>();
            services.AddSingleton<WindowsStartupService>();
            services.AddSingleton<PocketMC.Application.Interfaces.Networking.ILocalNetworkAddressService, PocketMC.Infrastructure.Networking.LocalNetworkAddressService>();
            services.AddSingleton<PocketMC.Infrastructure.Networking.LocalNetworkAddressService>();
            services.AddSingleton<ApplicationState>();
            services.AddSingleton<JobObject>();
            services.AddSingleton<WindowsToastNotificationService>();
            services.AddSingleton<INotificationService>(
                provider => provider.GetRequiredService<WindowsToastNotificationService>());
            services.AddSingleton<IExecutionStateApi, Kernel32ExecutionStateApi>();
            services.AddSingleton<SleepPreventionService>();
            services.AddSingleton<ServerSleepPreventionCoordinator>();
            services.AddHttpClient<PocketMC.Infrastructure.AI.Providers.GeminiProvider>(c => { c.Timeout = TimeSpan.FromMinutes(3); });
            services.AddTransient<PocketMC.Application.Interfaces.AI.ILlmProvider>(sp => sp.GetRequiredService<PocketMC.Infrastructure.AI.Providers.GeminiProvider>());
            
            services.AddHttpClient<PocketMC.Infrastructure.AI.Providers.OpenAiProvider>(c => { c.Timeout = TimeSpan.FromMinutes(3); });
            services.AddTransient<PocketMC.Application.Interfaces.AI.ILlmProvider>(sp => sp.GetRequiredService<PocketMC.Infrastructure.AI.Providers.OpenAiProvider>());
            
            services.AddHttpClient<PocketMC.Infrastructure.AI.Providers.ClaudeProvider>(c => { c.Timeout = TimeSpan.FromMinutes(3); });
            services.AddTransient<PocketMC.Application.Interfaces.AI.ILlmProvider>(sp => sp.GetRequiredService<PocketMC.Infrastructure.AI.Providers.ClaudeProvider>());
            
            services.AddHttpClient<PocketMC.Infrastructure.AI.Providers.MistralProvider>(c => { c.Timeout = TimeSpan.FromMinutes(3); });
            services.AddTransient<PocketMC.Application.Interfaces.AI.ILlmProvider>(sp => sp.GetRequiredService<PocketMC.Infrastructure.AI.Providers.MistralProvider>());
            
            services.AddHttpClient<PocketMC.Infrastructure.AI.Providers.GroqProvider>(c => { c.Timeout = TimeSpan.FromMinutes(3); });
            services.AddTransient<PocketMC.Application.Interfaces.AI.ILlmProvider>(sp => sp.GetRequiredService<PocketMC.Infrastructure.AI.Providers.GroqProvider>());
            
            services.AddHttpClient<PocketMC.Infrastructure.AI.Providers.OllamaProvider>(c => { c.Timeout = TimeSpan.FromMinutes(3); });
            services.AddTransient<PocketMC.Application.Interfaces.AI.ILlmProvider>(sp => sp.GetRequiredService<PocketMC.Infrastructure.AI.Providers.OllamaProvider>());
            
            services.AddSingleton<PocketMC.Application.Interfaces.AI.ILlmProviderFactory, PocketMC.Infrastructure.AI.LlmProviderFactory>();

            services.AddHttpClient<PocketMC.Infrastructure.AI.OllamaService>(c => { c.Timeout = TimeSpan.FromMinutes(30); });
            services.AddSingleton<PocketMC.Application.Interfaces.AI.IOllamaService>(sp => sp.GetRequiredService<PocketMC.Infrastructure.AI.OllamaService>());

services.AddSingleton<PocketMC.Desktop.Features.Intelligence.SummaryStorageService>();
            services.AddSingleton<PocketMC.Desktop.Features.Intelligence.SessionSummarizationService>();

            // Singleton so that the same download pipeline is shared across all
            // callers and cannot be started twice by accident.
            services.AddSingleton<UpdateService>();
            services.AddSingleton<IApplicationLifecycleService, ApplicationLifecycleService>();
            services.AddSingleton<WhatsNewService>();
            services.AddSingleton<NewsTextParser>();
            services.AddHttpClient("PocketMC.News", client =>
            {
                client.Timeout = TimeSpan.FromSeconds(20);
                client.DefaultRequestHeaders.UserAgent.ParseAdd($"PocketMC-Desktop/{AppConfig.AppVersion}");
                client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            }).AddStandardResilience();
            services.AddSingleton<NewsService>();

            return services;
        }

        public static IServiceCollection AddPresentation(this IServiceCollection services)
        {
            services.AddSingleton<IShellUIStateService, ShellUIStateService>();
            services.AddSingleton<AccentColorService>();
            services.AddSingleton<IShellVisualService, ShellVisualService>();
            services.AddSingleton<ShellStartupCoordinator>();
            services.AddSingleton<ShellViewModel>();
            services.AddSingleton<TrayIconViewModel>();
            services.AddSingleton(provider =>
            {
                var client = new System.Net.Http.HttpClient { Timeout = System.TimeSpan.FromSeconds(30) };
                return new VoxelPortRuntime(
                    (url, destination, sha256, progress, token) =>
                        provider.GetRequiredService<DownloaderService>().DownloadFileAsync(url, destination, sha256, "SHA256", progress, token),
                    (url, token) => client.GetByteArrayAsync(url, token));
            });
            services.AddSingleton(provider =>
            {
                var state = provider.GetRequiredService<ApplicationState>();
                return new VoxelPortAccount(VoxelPortAccount.Installed(() => state.GetRequiredAppRootPath()));
            });
            services.AddSingleton(provider =>
            {
                var state = provider.GetRequiredService<ApplicationState>();
                var runtime = provider.GetRequiredService<VoxelPortRuntime>();
                var geyser = provider.GetRequiredService<PocketMC.Application.Interfaces.Instances.IGeyserDetector>();
                return new VoxelPortLaunchArguments(
                    VoxelPortAccount.Installed(() => state.GetRequiredAppRootPath()),
                    geyser.IsGeyserInstalled,
                    (root, token) => runtime.EnsureInstalledAsync(root, null, token),
                    provider.GetService<Microsoft.Extensions.Logging.ILogger<VoxelPortLaunchArguments>>());
            });
            services.AddSingleton(provider =>
            {
                var state = provider.GetRequiredService<ApplicationState>();
                var runtime = provider.GetRequiredService<VoxelPortRuntime>();
                var schedule = new VoxelPortUpdateSchedule(
                    () => state.IsConfigured && state.Settings.VoxelPortAutoUpdate,
                    () => runtime.IsInstalled(state.GetRequiredAppRootPath()),
                    token => runtime.CheckForUpdateAsync(state.GetRequiredAppRootPath(), token),
                    provider.GetService<Microsoft.Extensions.Logging.ILogger<VoxelPortUpdateSchedule>>());
                schedule.Start();
                return schedule;
            });
            services.AddSingleton(_ => new TunnelLog());
            services.AddSingleton(provider =>
            {
                var state = provider.GetRequiredService<ApplicationState>();
                var runtime = provider.GetRequiredService<VoxelPortRuntime>();
                var account = provider.GetRequiredService<VoxelPortAccount>();
                var registry = provider.GetRequiredService<PocketMC.Application.Services.Instances.InstanceRegistry>();
                var jobObject = provider.GetRequiredService<JobObject>();
                string Root() => state.GetRequiredAppRootPath();
                return new CustomTunnelRunner(
                    new CustomTunnelStore(() => System.IO.Path.Combine(VoxelPortRuntime.FolderIn(Root()), "custom-tunnels.json")),
                    VoxelPortAccount.Installed(Root),
                    async tunnel =>
                    {
                        await runtime.EnsureInstalledAsync(Root());
                        // Forwarding other games arrived in agent 1.0.1.
                        if (CustomTunnelTypes.IsCustom(tunnel.Type) && System.Version.Parse(runtime.InstalledVersion(Root())!) < new System.Version(1, 0, 1))
                        {
                            await runtime.CheckForUpdateAsync(Root());
                            if (System.Version.Parse(runtime.InstalledVersion(Root())!) < new System.Version(1, 0, 1))
                            {
                                throw new System.InvalidOperationException("Custom tunnels need a newer VoxelPort agent, which is not published yet.");
                            }
                        }
                    },
                    async () =>
                    {
                        try
                        {
                            await runtime.EnsureInstalledAsync(Root());
                            return (await account.RunAsync(VoxelPortRuntime.DataIn(Root()), VoxelPortAccountCommand.Status)).Rank;
                        }
                        catch (System.Exception)
                        {
                            // Not knowing the rank stops custom tunnels, with a message saying so.
                            return null;
                        }
                    },
                    () => registry.GetAll().Any(m => m.TunnelProvider == TunnelProviders.VoxelPort && m.VoxelPortPrimary),
                    () => VoxelPortRuntime.DataIn(Root()),
                    provider.GetRequiredService<TunnelLog>(),
                    share =>
                    {
                        try
                        {
                            jobObject.AddProcess(share.Handle);
                        }
                        catch (System.Exception)
                        {
                            // The agent also stops when its input closes.
                        }
                    });
            });
            services.AddTransient<CustomTunnelsPanel>();
            services.AddSingleton<VoxelPortTunnelCoordinator>();
            services.AddSingleton<IVoxelPortControl, VoxelPortControl>();
            services.AddTransient<VoxelPortCardViewModel>();
            services.AddTransient<VoxelPortCard>();
            services.AddSingleton<IVoxelPortSharing>(provider => provider.GetRequiredService<VoxelPortTunnelCoordinator>());
            services.AddSingleton<InstanceTunnelOrchestrator>();
            services.AddSingleton<IPlayitDialogService, PlayitDialogService>();

            services.AddTransient<MainWindow>();
            services.AddTransient<JavaSetupPage>();
            services.AddTransient<TunnelPage>();
            services.AddTransient<PlayitStatusPage>();
            services.AddSingleton(_ =>
            {
                var client = new System.Net.Http.HttpClient();
                return new VoxelPortStatusService((url, token) => client.GetStringAsync(url, token));
            });
            services.AddTransient<PlayitStatusViewModel>();
            services.AddTransient<PortsMapPage>();
            services.AddTransient<AboutPage>();
            services.AddTransient<NewsPage>();
            services.AddTransient<AppSettingsPage>();
            services.AddTransient<RootDirectorySetupPage>();
            services.AddTransient<PocketMC.Desktop.Features.RemoteControl.UI.RemoteControlPage>();
            services.AddTransient<PocketMC.Desktop.Features.Setup.ViewModels.RemoteControlSettingsViewModel>();

            services.AddTransient<DashboardInstanceListViewModel>();
            services.AddTransient<DashboardMetricsViewModel>();
            services.AddTransient<DashboardActionsViewModel>();
            services.AddTransient<DashboardViewModel>();
            services.AddTransient<ServerSettingsViewModel>();
            services.AddTransient<CloudBackupSettingsViewModel>();
            services.AddTransient<PocketMC.Desktop.Features.Instances.ImportExport.InstanceImportViewModel>();
            services.AddTransient<PocketMC.Desktop.Features.Instances.ImportExport.InstanceImportPage>();

            services.AddTransient<DashboardPage>();
            services.AddTransient<NewInstancePage>();
            services.AddTransient<PluginBrowserPage>();
            services.AddTransient<ServerSettingsPage>();
            services.AddTransient<ServerConsolePage>();
            services.AddTransient<PlayerManagementPage>();
            return services;
        }
    }
}




