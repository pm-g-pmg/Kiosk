using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Kiosk.Client;

public partial class LockWindow : Window
{
    private readonly App _app;
    private bool _busy;

    public LockWindow(App app)
    {
        _app = app;
        InitializeComponent();
        CafeTitle.Text = app.Config.CafeName;
        CoverAllScreens();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.Invoke(CoverAllScreens);
        Deactivated += (_, _) => { if (IsVisible) BringToFront(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) { PassBox.Clear(); UserBox.Focus(); } };
    }

    private void CoverAllScreens()
    {
        WindowState = WindowState.Normal;
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
    }

    /// <summary>Never closable by the patron (Alt+F4 etc.).</summary>
    protected override void OnClosing(CancelEventArgs e) { e.Cancel = true; }

    public void SetStatus(string? message, bool busy, bool faulted)
    {
        if (!_busy) StatusText.Text = message ?? "";
        Form.IsEnabled = !busy && !faulted && !_busy;
    }

    public void BringToFront()
    {
        Topmost = true;
        Activate();
        var h = new WindowInteropHelper(this).Handle;
        if (h != IntPtr.Zero) SetForegroundWindow(h);
    }

    private async void OnSignIn(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var user = UserBox.Text.Trim();
        var pass = PassBox.Password;
        if (user.Length == 0 || pass.Length == 0) { StatusText.Text = "Enter your username and password."; return; }
        _busy = true;
        Form.IsEnabled = false;
        StatusText.Text = "Signing in…";
        var success = false;
        try
        {
            var resp = await _app.SignInAsync(user, pass);
            PassBox.Clear();
            if (resp is null) StatusText.Text = "Can't reach the kiosk service. Please ask the front desk.";
            else if (!resp.Ok) StatusText.Text = resp.Message ?? "Sign-in failed.";
            else { UserBox.Clear(); success = true; }
        }
        finally
        {
            _busy = false;
            Form.IsEnabled = true;
            // Disabling the form drops keyboard focus; put the patron straight back in the password box.
            if (!success) { Activate(); PassBox.Focus(); }
        }
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
}
