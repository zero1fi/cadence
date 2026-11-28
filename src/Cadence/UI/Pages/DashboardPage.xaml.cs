using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Cadence.Core;
using Cadence.Services;

namespace Cadence.UI.Pages;

public partial class DashboardPage : UserControl
{
    private AppController? _app;

    public DashboardPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _app = DataContext as AppController;
            if (_app == null) return;
            _app.PropertyChanged += OnAppChanged;
            Loc.Changed += UpdateHero;
            UpdateHero();
        };
        Unloaded += (_, _) =>
        {
            Loc.Changed -= UpdateHero;
            if (_app != null) _app.PropertyChanged -= OnAppChanged;
        };
    }

    private void OnAppChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppController.IsRunning) or nameof(AppController.PowerOn) or nameof(AppController.StatusKind))
            UpdateHero();
    }

    /// <summary>While running the disc shows the measured rate; while idle it shows the target.</summary>
    private void UpdateHero()
    {
        if (_app == null) return;
        bool running = _app.IsRunning;
        LiveNumber.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        TargetNumber.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        PowerCaption.Text = Loc.T(running ? "C.Hero.Live" : "C.Hero.Target");
        PowerIcon.Text = _app.PowerOn ? "" : (_app.IsHoldMode ? "" : "");
    }
}
