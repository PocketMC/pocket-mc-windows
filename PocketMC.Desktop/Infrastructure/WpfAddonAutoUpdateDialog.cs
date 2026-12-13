using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PocketMC.Application.Interfaces.Mods;
using PocketMC.Application.Services.Mods;
using PocketMC.Desktop.Core.Interfaces;
using PocketMC.Domain.Models;

namespace PocketMC.Desktop.Infrastructure
{
    /// <summary>
    /// WPF implementation of <see cref="IAddonAutoUpdateDialog"/> that hosts
    /// <see cref="AddonUpdateDialogWindow"/> on the UI dispatcher when startup updates are available.
    /// </summary>
    public sealed class WpfAddonAutoUpdateDialog : IAddonAutoUpdateDialog
    {
        private readonly IAppDispatcher _dispatcher;

        public WpfAddonAutoUpdateDialog(IAppDispatcher dispatcher)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        }

        public async Task<bool> ShowAutoUpdateDialogAsync(
            IReadOnlyList<AutoUpdateDialogItem> items,
            Func<AutoUpdateDialogItem, IProgress<DownloadProgress>, CancellationToken, Task> installAction)
        {
            if (items == null || items.Count == 0)
            {
                return false;
            }

            bool anyInstalled = false;
            await _dispatcher.InvokeAsync(() =>
            {
                var rowToItem = new Dictionary<AddonUpdateRowViewModel, AutoUpdateDialogItem>();
                var rows = items.Select(item =>
                {
                    var row = new AddonUpdateRowViewModel
                    {
                        DisplayName = item.DisplayName,
                        InstalledVersion = item.InstalledVersion,
                        LatestVersion = item.LatestVersion,
                        UpdateInfo = new AddonUpdateInfo
                        {
                            LatestVersionId = item.UpdateInfo.LatestVersionId,
                            LatestVersionName = item.UpdateInfo.LatestVersionName,
                            LatestFileName = item.UpdateInfo.LatestFileName,
                            LatestDownloadUrl = item.UpdateInfo.LatestDownloadUrl,
                            ProjectTitle = item.UpdateInfo.ProjectTitle,
                            Hash = item.UpdateInfo.Hash,
                            HashType = item.UpdateInfo.HashType,
                            ReleaseType = item.UpdateInfo.ReleaseType ?? "release",
                            Warnings = item.UpdateInfo.Warnings?.ToArray() ?? Array.Empty<string>()
                        },
                        OldFileName = item.OldFileName,
                        Provider = item.Provider,
                        ProjectId = item.ProjectId,
                        OriginalVM = item
                    };
                    rowToItem[row] = item;
                    return row;
                }).ToList();

                var dialog = new AddonUpdateDialogWindow();
                dialog.SetItems(rows);
                dialog.InstallAction = (row, progress, ct) => installAction(rowToItem[row], progress, ct);

                try
                {
                    var mainWindow = System.Windows.Application.Current?.MainWindow;
                    if (mainWindow != null && mainWindow.IsLoaded && mainWindow.IsVisible)
                    {
                        dialog.Owner = mainWindow;
                    }
                }
                catch
                {
                    // Ignore owner assignment failures if shutting down or headless.
                }

                dialog.ShowDialog();
                anyInstalled = dialog.AnyInstalled;
            });

            return anyInstalled;
        }
    }
}
