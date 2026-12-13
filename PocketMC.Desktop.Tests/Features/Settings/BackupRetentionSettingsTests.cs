using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PocketMC.Desktop.Core.Interfaces;
using PocketMC.Desktop.Features.Settings;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Desktop.Tests.TestSupport.Utilities;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Backups;
using PocketMC.Infrastructure.Configuration;
using PocketMC.Infrastructure.Instances;

namespace PocketMC.Desktop.Tests.Features.Settings;

public sealed class BackupRetentionSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PocketMC-BackupRetentionVM-" + Guid.NewGuid().ToString("N"));

    public BackupRetentionSettingsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    [Fact]
    public void InstanceMetadata_LegacyJsonWithoutRetentionFlags_UsesSafeDefaults()
    {
        const string legacyJson = """
        {
          "Id": "22222222-2222-2222-2222-222222222222",
          "Name": "Legacy Backups",
          "BackupIntervalHours": 12,
          "MaxBackupsToKeep": 5
        }
        """;

        InstanceMetadata? metadata = JsonSerializer.Deserialize<InstanceMetadata>(legacyJson);

        Assert.NotNull(metadata);
        Assert.True(metadata.EnableAutomatedBackupRetention);
        Assert.False(metadata.ExcludeManualBackupsFromKeepLimit);
        Assert.Equal(12, metadata.BackupIntervalHours);
        Assert.Equal(5, metadata.MaxBackupsToKeep);
    }

    [Fact]
    public void SettingsBackupsVM_SuppressesOverdueScheduleWarningWhenAutomatedRetentionDisabled()
    {
        var metadata = new InstanceMetadata
        {
            Id = Guid.NewGuid(),
            Name = "Manual Only",
            BackupIntervalHours = 12,
            MaxBackupsToKeep = 1,
            EnableAutomatedBackupRetention = false,
            ExcludeManualBackupsFromKeepLimit = true,
            LastBackupTime = DateTime.UtcNow.AddDays(-3)
        };
        string serverDir = Path.Combine(_root, "server");
        Directory.CreateDirectory(serverDir);

        var vm = new SettingsBackupsVM(
            metadata,
            serverDir,
            (BackupService)RuntimeHelpers.GetUninitializedObject(typeof(BackupService)),
            new StubDialogService(),
            new ImmediateDispatcher(),
            () => false,
            () => { });

        vm.LoadBackups();

        Assert.False(vm.EnableAutomatedBackupRetention);
        Assert.True(vm.ExcludeManualBackupsFromKeepLimit);
        Assert.DoesNotContain("Scheduled backup is overdue", vm.HealthWarningText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Consider creating your first backup now", vm.HealthWarningText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ServerSettingsPage_ExposesAutomatedDataRetentionAndManualExemptionToggles()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Settings",
            "ServerSettingsPage.xaml"));

        Assert.Contains("Backups.EnableAutomatedBackupRetention", xaml, StringComparison.Ordinal);
        Assert.Contains("Backups.ExcludeManualBackupsFromKeepLimit", xaml, StringComparison.Ordinal);
    }

    private sealed class ImmediateDispatcher : IAppDispatcher
    {
        public void Invoke(Action action) => action();
        public Task InvokeAsync(Func<Task> action) => action();
        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }

    private sealed class StubDialogService : IDialogService
    {
        public Task<DialogResult> ShowDialogAsync(string title, string message, DialogType type = DialogType.Information, bool showCancel = false, string? primaryButtonText = null, string? secondaryButtonText = null, string? cancelButtonText = null, string? linkText = null, string? linkUrl = null) => Task.FromResult(DialogResult.No);
        public void ShowMessage(string title, string message, DialogType type = DialogType.Information) { }
        public Task<string?> OpenFolderDialogAsync(string title) => Task.FromResult<string?>(null);
        public Task<string?> OpenFileDialogAsync(string title, string filter = "All Files (*.*)|*.*") => Task.FromResult<string?>(null);
        public Task<(string? Username, string? Password)> PromptCredentialsAsync(string title, string message, bool askUsername, bool askPassword) => Task.FromResult<(string?, string?)>((null, null));
        public Task<string[]> OpenFilesDialogAsync(string title, string filter = "All Files (*.*)|*.*") => Task.FromResult(Array.Empty<string>());
        public Task ShowProgressDialogAsync(string title, string message, Func<IProgress<double>, Task> action) => action(new Progress<double>());
        public Task ShowProgressDialogAsync(string title, string message, Func<IProgress<ProgressDialogUpdate>, Task> action) => action(new Progress<ProgressDialogUpdate>());
    }
}
