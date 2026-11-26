using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using StreamStudio.Core.Presentation.Recording;

namespace StreamStudio.App.Recording;

/// <summary>One thing the recorder can listen to: whether it's on, which device, how loud it is, and what's wrong with it.</summary>
internal sealed partial class RecorderSourceRow : UserControl
{
    private IReadOnlyList<DeviceChoice> _choices = [];
    private string? _problem;
    private bool _updating;

    public RecorderSourceRow()
    {
        InitializeComponent();
        PrivacyButton.Content = RecorderPresenter.PrivacyLabel;
        RetryButton.Content = RecorderPresenter.RetryLabel;
    }

    /// <summary>She turned this source on or off.</summary>
    public event EventHandler<bool>? EnabledChanged;

    /// <summary>She chose a device (null is the one Windows uses).</summary>
    public event EventHandler<string?>? DeviceChosen;

    /// <summary>She asked to try listening again.</summary>
    public event EventHandler? RetryRequested;

    /// <summary>She asked for the Windows settings page that lets a program use the microphone.</summary>
    public event EventHandler? PrivacyRequested;

    /// <summary>The list of devices is open, so the Esc key belongs to it.</summary>
    public bool IsPickingDevice => Devices.IsDropDownOpen;

    /// <summary>The controls of the row need names a program can find them by, such as "Microphone".</summary>
    public void Identify(string name)
    {
        AutomationProperties.SetAutomationId(Toggle, $"Recorder{name}Toggle");
        AutomationProperties.SetAutomationId(Devices, $"Recorder{name}Device");
        AutomationProperties.SetAutomationId(ProblemText, $"Recorder{name}Problem");
        AutomationProperties.SetAutomationId(PrivacyButton, $"Recorder{name}Privacy");
        AutomationProperties.SetAutomationId(RetryButton, $"Recorder{name}Retry");
    }

    public void Apply(RecorderSourceView view)
    {
        _updating = true;
        try
        {
            Toggle.Content = view.Label;
            Toggle.IsChecked = view.On;
            Toggle.IsEnabled = view.CanChange;
            AutomationProperties.SetName(Devices, $"{view.Label} device");

            if (!view.Choices.SequenceEqual(_choices))
            {
                _choices = view.Choices;
                Devices.ItemsSource = view.Choices;
            }

            if (Devices.SelectedIndex != view.SelectedIndex)
            {
                Devices.SelectedIndex = view.SelectedIndex;
            }

            Devices.IsEnabled = view.CanChange;

            // A source that is off still lets her pick its device; it just looks quiet. The list is locked while recording and looks it.
            Devices.Opacity = view.On && view.CanChange ? 1 : 0.55;
            Meter.Level = view.On ? view.Level : 0;
            Meter.Opacity = view.On ? 1 : 0.4;

            Trouble.Visibility = view.Problem is null ? Visibility.Collapsed : Visibility.Visible;
            if (view.Problem != _problem)
            {
                _problem = view.Problem;
                ProblemText.Text = view.Problem ?? string.Empty;
                if (view.Problem is not null)
                {
                    RecorderAutomation.Announce(ProblemText);
                }
            }

            PrivacyButton.Visibility = view.CanOpenPrivacySettings ? Visibility.Visible : Visibility.Collapsed;
            RetryButton.Visibility = view.CanRetry ? Visibility.Visible : Visibility.Collapsed;
            RetryButton.Margin = new Thickness(view.CanOpenPrivacySettings ? 8 : 0, 0, 0, 0);
            ProblemButtons.Visibility = view.CanOpenPrivacySettings || view.CanRetry ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _updating = false;
        }
    }

    private void OnToggleClick(object sender, RoutedEventArgs e) => EnabledChanged?.Invoke(this, Toggle.IsChecked == true);

    private void OnDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && Devices.SelectedItem is DeviceChoice choice)
        {
            DeviceChosen?.Invoke(this, choice.Id);
        }
    }

    private void OnRetryClick(object sender, RoutedEventArgs e) => RetryRequested?.Invoke(this, EventArgs.Empty);

    private void OnPrivacyClick(object sender, RoutedEventArgs e) => PrivacyRequested?.Invoke(this, EventArgs.Empty);
}
