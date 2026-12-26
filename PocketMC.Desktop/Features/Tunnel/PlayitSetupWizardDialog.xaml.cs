using System;
using System.Diagnostics;
using PocketMC.Desktop.Localization;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Extensions.Logging;
using PocketMC.Application.Interfaces;
using Wpf.Ui.Controls;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Tunnel;

namespace PocketMC.Desktop.Features.Tunnel
{
    public partial class PlayitSetupWizardDialog : FluentWindow
    {
        private readonly PlayitAgentService _playitAgentService;
        private readonly PlayitPartnerProvisioningClient _partnerProvisioningClient;
        private readonly ILogger<PlayitSetupWizardDialog> _logger;

        private int _currentStep = 1;
        private int _closeRequested;
        private bool _isConnecting;
        private CancellationTokenSource? _connectCancellation;

        private readonly Border[] _stepDots;
        private readonly StackPanel[] _stepPanels;

        public bool SetupCompleted { get; private set; }

        public PlayitSetupWizardDialog(
            PlayitAgentService playitAgentService,
            PlayitPartnerProvisioningClient partnerProvisioningClient,
            ILogger<PlayitSetupWizardDialog> logger,
            PocketMC.Desktop.Features.Shell.Interfaces.IShellVisualService visualService)
        {
            InitializeComponent();
            visualService.ApplyThemeToDialog(this);
            _playitAgentService = playitAgentService;
            _partnerProvisioningClient = partnerProvisioningClient;
            _logger = logger;

            _stepDots = new[] { StepDot1, StepDot2 };
            _stepPanels = new[] { Step1Panel, Step2Panel };

            // Keep the native dialog cancel contract while idle. During provisioning
            // Escape must cancel the operation, not let WPF close the dialog before
            // the client determines whether the one-use setup code was submitted.
            PreviewKeyDown += OnPreviewKeyDown;
            Closing += (_, e) =>
            {
                if (_isConnecting && !SetupCompleted)
                {
                    e.Cancel = true;
                    _connectCancellation?.Cancel();
                }
            };
            UpdateStepVisuals();
        }

        // --- Step Navigation ---

        private void GoToStep(int step)
        {
            _currentStep = Math.Clamp(step, 1, 2);
            UpdateStepVisuals();
        }

        private void UpdateStepVisuals()
        {
            for (int i = 0; i < _stepPanels.Length; i++)
            {
                _stepPanels[i].Visibility = i == _currentStep - 1 ? Visibility.Visible : Visibility.Collapsed;
            }

            for (int i = 0; i < _stepDots.Length; i++)
            {
                bool isActive = i == _currentStep - 1;
                bool isCompleted = i < _currentStep - 1;
                _stepDots[i].Background = isActive
                    ? new SolidColorBrush(Color.FromRgb(0x89, 0xB4, 0xFA))
                    : isCompleted
                        ? new SolidColorBrush(Color.FromRgb(0xA6, 0xE3, 0xA1))
                        : new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));

                if (_stepDots[i].Child is System.Windows.Controls.TextBlock label)
                {
                    label.Foreground = (isActive || isCompleted) ? Brushes.White : new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF));
                    label.Text = isCompleted ? "✓" : (i + 1).ToString();
                }
            }

            // Update title
            TxtStepTitle.Text = _currentStep switch
            {
                1 => L.T("Get your Setup Code"),
                2 => L.T("Paste Code & Connect"),
                _ => L.T("Setup")
            };

            // Show/hide nav buttons
            BtnPrevStep.Visibility = _currentStep > 1 ? Visibility.Visible : Visibility.Collapsed;
            BtnNextStep.Visibility = _currentStep < 2 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BtnNextStep_Click(object sender, RoutedEventArgs e)
        {
            if (_currentStep < 2)
            {
                GoToStep(_currentStep + 1);
            }
        }

        private void BtnPrevStep_Click(object sender, RoutedEventArgs e)
        {
            if (_currentStep > 1)
            {
                GoToStep(_currentStep - 1);
            }
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || !_isConnecting) return;
            e.Handled = true;
            _connectCancellation?.Cancel();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            if (_isConnecting)
            {
                _connectCancellation?.Cancel();
                return;
            }
            RequestClose();
        }

        private void BtnStandalonePlayit_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = "https://playit.gg/download", UseShellExecute = true });
            }
            catch (Exception)
            {
                ShowConnectError("Open playit.gg/download in your browser to use standalone Playit.");
            }
        }

        // --- Step 1: Open Setup Page ---

        private void BtnOpenSetupPage_Click(object sender, RoutedEventArgs e)
        {
            Uri? setupUri = _partnerProvisioningClient.GetSetupPageUri();
            if (setupUri == null) return;

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = setupUri.AbsoluteUri,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to open the Playit setup page.");
            }

            // Auto-advance to step 2 after opening
            GoToStep(2);
        }

        // --- Step 2: Connect ---

        private async void BtnWizardConnect_Click(object sender, RoutedEventArgs e)
        {
            string code = TxtWizardSetupCode.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(code))
            {
                ShowConnectError("Please paste the setup code from Playit.");
                return;
            }

            await ConnectAsync(code);
        }

        private async Task ConnectAsync(string setupCode)
        {
            if (_isConnecting) return;
            _isConnecting = true;
            using var cancellation = new CancellationTokenSource();
            _connectCancellation = cancellation;
            BtnCancel.IsCancel = false;
            BtnPrevStep.IsEnabled = false;
            BtnWizardConnect.IsEnabled = false;
            TxtWizardSetupCode.IsEnabled = false;
            TxtConnectStatus.Visibility = Visibility.Collapsed;
            ConnectingPanel.Visibility = Visibility.Visible;
            TxtConnectingStatus.Text = L.T("Provisioning agent...");

            try
            {
                PlayitPartnerCreateAgentResult result =
                    await _playitAgentService.ConnectWithSetupCodeAsync(setupCode, cancellation.Token);

                if (result.Success)
                {
                    TxtWizardSetupCode.Clear();
                    TxtConnectingStatus.Text = L.T("Agent linked! Closing...");
                    ShowConnectSuccess();
                }
                else
                {
                    if (result.Failure is ProvisioningFailure.SetupCodeRejected or ProvisioningFailure.OutcomeUnknown)
                        TxtWizardSetupCode.Clear();
                    ShowConnectError(result.ErrorMessage ?? "Could not provision the Playit agent.", result.CorrelationId);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Playit setup failed ({FailureType}).", ex.GetType().Name);
                TxtWizardSetupCode.Clear();
                ShowConnectError(PlayitPartnerCreateAgentResult.Failed(ProvisioningFailure.OutcomeUnknown).ErrorMessage!);
            }
            finally
            {
                _isConnecting = false;
                _connectCancellation = null;
                BtnCancel.IsCancel = true;
                BtnPrevStep.IsEnabled = true;
                BtnWizardConnect.IsEnabled = true;
                TxtWizardSetupCode.IsEnabled = true;
            }
        }

        private void ShowConnectError(string message, string? correlationId = null)
        {
            ConnectingPanel.Visibility = Visibility.Collapsed;
            TxtConnectStatus.Text = L.T(message) + (correlationId == null ? string.Empty : $"\n{L.T("Reference ID")}: {correlationId}");
            TxtConnectStatus.Foreground = Brushes.Orange;
            TxtConnectStatus.Visibility = Visibility.Visible;
        }

        private void ShowConnectSuccess()
        {
            if (SetupCompleted) return; // Prevent multiple triggers
            SetupCompleted = true;

            ConnectingPanel.Visibility = Visibility.Collapsed;
            TxtConnectStatus.Text = L.T("✓ Agent linked successfully!");
            TxtConnectStatus.Foreground = Brushes.LimeGreen;
            TxtConnectStatus.Visibility = Visibility.Visible;

            // Auto-close after a short delay
            var timer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(1200)
            };
            timer.Tick += (s, args) =>
            {
                timer.Stop();
                RequestClose();
            };
            timer.Start();
        }

        private void RequestClose()
        {
            if (_isConnecting && !SetupCompleted) { _connectCancellation?.Cancel(); return; }
            if (Interlocked.Exchange(ref _closeRequested, 1) != 0) return;
            DialogResult = SetupCompleted;
        }
    }
}
