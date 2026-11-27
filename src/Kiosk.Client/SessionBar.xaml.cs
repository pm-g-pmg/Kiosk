using System.ComponentModel;
using System.Windows;
using Kiosk.Contracts;

namespace Kiosk.Client;

/// <summary>Small always-on-top bar while signed in: who, time left, app launchers, sign out.</summary>
public partial class SessionBar : Window
{
    private readonly App _app;

    public SessionBar(App app)
    {
        _app = app;
        InitializeComponent();
        Launchers.ItemsSource = app.Config.Launchers;
        SizeChanged += (_, _) => Place();
    }

    private void Place()
    {
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - ActualWidth - 12;
        Top = wa.Top + 12;
    }

    protected override void OnClosing(CancelEventArgs e) { e.Cancel = true; }

    public void Update(AgentResponse r)
    {
        NameText.Text = r.DisplayName ?? "";
        if (r.ExpiresAt is { } exp)
        {
            var left = exp - DateTimeOffset.UtcNow;
            var mins = Math.Max(0, (int)Math.Ceiling(left.TotalMinutes));
            TimeText.Text = mins >= 60 ? $"{mins / 60} h {mins % 60} min left" : $"{mins} min left";
        }

        string? warn = null;
        var idle = NativeMethods.IdleSeconds();
        if (r.IdleWarningSeconds is int w && r.IdleTimeoutSeconds is int t && idle >= w)
            warn = $"Are you still there? You'll be signed out in {Math.Max(0, t - idle)} s. Move the mouse to stay signed in.";
        else if (r.ExpiresAt is { } e && e - DateTimeOffset.UtcNow < TimeSpan.FromMinutes(5)
                 && !(r.SessionStartedAt is { } st && DateTimeOffset.UtcNow - st < TimeSpan.FromMinutes(1)))
            warn = "Less than 5 minutes left. Save your work.";
        WarnText.Text = warn ?? "";
        WarnText.Visibility = warn is null ? Visibility.Collapsed : Visibility.Visible;
        Place();
    }

    private void OnLaunch(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: LauncherEntry entry }) _app.Launch(entry);
    }

    private async void OnSignOut(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Sign out now?", _app.Config.CafeName, MessageBoxButton.YesNo) == MessageBoxResult.Yes)
            await _app.SignOutAsync();
    }
}
