using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls.Primitives;

namespace AgyQuotaMonitor.App.Controls;

/// <summary>
/// Fluent 2 inspired ToggleSwitch ported from CampusGate Hub-B (ModernWpfKit).
/// Inherits ToggleButton for native Space activation and UI Automation TogglePattern support.
/// Styled via implicit style in Theme/ModernControls.xaml.
/// </summary>
internal class ModernToggleSwitch : ToggleButton
{
    public static readonly DependencyProperty OnContentProperty =
        DependencyProperty.Register(
            nameof(OnContent),
            typeof(object),
            typeof(ModernToggleSwitch),
            new PropertyMetadata("On"));

    public static readonly DependencyProperty OffContentProperty =
        DependencyProperty.Register(
            nameof(OffContent),
            typeof(object),
            typeof(ModernToggleSwitch),
            new PropertyMetadata("Off"));

    public static readonly DependencyProperty ShowStateLabelProperty =
        DependencyProperty.Register(
            nameof(ShowStateLabel),
            typeof(bool),
            typeof(ModernToggleSwitch),
            new PropertyMetadata(true));

    public object? OnContent
    {
        get => GetValue(OnContentProperty);
        set => SetValue(OnContentProperty, value);
    }

    public object? OffContent
    {
        get => GetValue(OffContentProperty);
        set => SetValue(OffContentProperty, value);
    }

    public bool ShowStateLabel
    {
        get => (bool)GetValue(ShowStateLabelProperty);
        set => SetValue(ShowStateLabelProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ModernToggleSwitchAutomationPeer(this);
}

internal sealed class ModernToggleSwitchAutomationPeer : ToggleButtonAutomationPeer
{
    public ModernToggleSwitchAutomationPeer(ModernToggleSwitch owner) : base(owner) { }

    protected override string GetClassNameCore() => nameof(ModernToggleSwitch);
}
