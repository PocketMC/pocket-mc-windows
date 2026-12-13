using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using PocketMC.Desktop.Core.Mvvm;
using PocketMC.Desktop.Localization;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Marketplace;

namespace PocketMC.Desktop.Features.Marketplace
{
    public class DependencyConfirmationViewModel : ViewModelBase
    {
        public ObservableCollection<ResolvedDependency> Dependencies { get; }

        public bool HasIncompatible { get; }
        public bool HasErrors { get; }
        public bool HasWarnings { get; }
        public bool HasNotices => HasIncompatible || HasFailedRequiredDependency || HasErrors || HasWarnings;
        public bool IsBlockingNotice => HasIncompatible || HasFailedRequiredDependency || HasErrors;

        public string BannerMessage
        {
            get
            {
                if (HasIncompatible)
                    return L.T("A conflicting item is installed. Disable or remove it before continuing.");
                if (HasFailedRequiredDependency || HasErrors)
                    return L.T("Some required dependencies could not be resolved.");
                if (HasWarnings)
                    return L.T("Some items were skipped or require your attention.");
                return string.Empty;
            }
        }

        public int SelectedCount => Dependencies.Count(d => d.IsSelected);

        public string SubtitleText => SelectedCount == 1
            ? L.T("1 item selected for installation on your server.")
            : L.F("{0} items selected for installation on your server.", SelectedCount);

        public ICommand ConfirmCommand { get; }
        public ICommand CancelCommand { get; }

        public bool? Result { get; private set; }

        public bool HasFailedRequiredDependency => Dependencies.Any(d => d.Type == DependencyType.Required && !string.IsNullOrEmpty(d.Error));

        public bool CanInstall => !HasIncompatible && !HasFailedRequiredDependency && Dependencies.Any(d => d.IsSelected);

        public DependencyConfirmationViewModel(IEnumerable<ResolvedDependency> dependencies)
        {
            Dependencies = new ObservableCollection<ResolvedDependency>(dependencies);

            foreach (var dep in Dependencies)
            {
                dep.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName == nameof(ResolvedDependency.IsSelected))
                    {
                        OnPropertyChanged(nameof(CanInstall));
                        OnPropertyChanged(nameof(SelectedCount));
                        OnPropertyChanged(nameof(SubtitleText));
                    }
                };
            }

            HasIncompatible = Dependencies.Any(d => d.Type == DependencyType.Incompatible);
            HasErrors = Dependencies.Any(d => !string.IsNullOrEmpty(d.Error));
            HasWarnings = Dependencies.Any(d => !string.IsNullOrEmpty(d.Warning) && string.IsNullOrEmpty(d.Error));

            ConfirmCommand = new RelayCommand(_ => { Result = true; CloseRequested?.Invoke(); });
            CancelCommand = new RelayCommand(_ => { Result = false; CloseRequested?.Invoke(); });
        }

        public event System.Action? CloseRequested;
    }
}
