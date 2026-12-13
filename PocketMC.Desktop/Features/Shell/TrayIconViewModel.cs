using PocketMC.Domain.Models;
using System;
using PocketMC.Desktop.Localization;
using System.Linq;
using System.Windows;
using PocketMC.Desktop.Core.Mvvm;
using PocketMC.Application.Services.Instances;
using PocketMC.Infrastructure.Instances;

namespace PocketMC.Desktop.Features.Shell
{
    public class TrayIconViewModel : ViewModelBase
    {
        private readonly ServerProcessManager _processManager;

        public TrayIconViewModel(ServerProcessManager processManager)
        {
            _processManager = processManager;
            _processManager.OnInstanceStateChanged += (id, state) => System.Windows.Application.Current.Dispatcher.InvokeAsync(UpdateTooltip);
            UpdateTooltip();
        }

        private string _tooltipText = L.T("PocketMC Desktop");
        public string TooltipText
        {
            get => _tooltipText;
            set => SetProperty(ref _tooltipText, value);
        }

        private Visibility _iconVisibility = Visibility.Collapsed;
        public Visibility IconVisibility
        {
            get => _iconVisibility;
            set => SetProperty(ref _iconVisibility, value);
        }

        public void EnsureVisible()
        {
            IconVisibility = Visibility.Visible;
            UpdateTooltip();
        }

        public void Hide()
        {
            IconVisibility = Visibility.Collapsed;
        }

        public void UpdateTooltip()
        {
            int runningCount = _processManager.ActiveProcesses.Count(p =>
                p.Value.State == PocketMC.Domain.Models.ServerState.Online ||
                p.Value.State == PocketMC.Domain.Models.ServerState.Starting);

            if (runningCount > 0)
                TooltipText = L.F("PocketMC Desktop - {0} server(s) running", runningCount);
            else
                TooltipText = L.T("PocketMC Desktop");
        }
    }
}

