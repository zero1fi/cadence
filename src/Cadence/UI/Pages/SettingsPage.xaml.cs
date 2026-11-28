using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Cadence.Core;
using Cadence.Services;

namespace Cadence.UI.Pages;

public partial class SettingsPage : UserControl
{
    private readonly MainWindow _window;

    public SettingsPage(MainWindow window)
    {
        _window = window;
        InitializeComponent();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"Cadence {version?.ToString(3) ?? "1.0.0"}";
    }

    private AppController App => (AppController)DataContext;

    private void OnDeleteProfile(object sender, RoutedEventArgs e)
    {
        var profile = App.ActiveProfile;
        if (App.Settings.Profiles.Count <= 1)
        {
            _window.ShowToast(Loc.T("C.Settings.CantDelete"), Loc.T("C.Settings.CantDelete.Detail"), ToastKind.Info);
            return;
        }
        _window.Confirm(Loc.F("C.Settings.DeleteTitle", profile.Name), Loc.T("C.Settings.DeleteMessage"), Loc.T("C.Settings.Delete"),
            () => App.DeleteProfileCommand.Execute(profile));
    }

    private void OnReset(object sender, RoutedEventArgs e)
    {
        _window.Confirm(Loc.T("C.Settings.ResetTitle"), Loc.T("C.Settings.ResetMessage"), Loc.T("C.Settings.Reset"),
            () => App.ResetToDefaults());
    }
}
