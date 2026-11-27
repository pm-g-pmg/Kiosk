using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Kiosk.Client;

public partial class LockWindow : Window
{
    private readonly App _app;
    private bool _busy;
    /// <summary>A sign-in error stays on screen until this time (or until the patron types), even though
    /// the periodic status refresh carries no message.</summary>
    private DateTime _localMessageUntil;

    public LockWindow(App app)
    {
        _app = app;
        InitializeComponent();
        CafeTitle.Text = app.Config.CafeName;
        CoverAllScreens();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.Invoke(CoverAllScreens);
        Deactivated += (_, _) => { if (IsVisible) BringToFront(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) ResetForm(); };
        ContentRendered += (_, _) => EnsureFieldFocused();
        UserBox.TextChanged += (_, _) => ClearLocalMessage();
        PassBox.PasswordChanged += (_, _) => ClearLocalMessage();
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
        if (!_busy && (message is not null || DateTime.UtcNow >= _localMessageUntil))
            StatusText.Text = message ?? "";
        Form.IsEnabled = !busy && !faulted && !_busy;
    }

    /// <summary>Fresh form for the next patron: empty fields, cursor in the username box.</summary>
    public void ResetForm()
    {
        PassBox.Clear();
        UserBox.Clear();
        UserBox.Focus();
    }

    /// <summary>
    /// Keystrokes must never go nowhere: if keyboard focus isn't in the form (e.g. right after the lock
    /// screen appears, or another window briefly took it), put it in the right box.
    /// </summary>
    private void EnsureFieldFocused()
    {
        if (!IsVisible || !Form.IsEnabled || UserBox.IsKeyboardFocused || PassBox.IsKeyboardFocused) return;
        if (UserBox.Text.Length > 0) PassBox.Focus(); else UserBox.Focus();
    }

    private void ShowLocalMessage(string text)
    {
        StatusText.Text = text;
        _localMessageUntil = DateTime.UtcNow.AddSeconds(15);
    }

    private void ClearLocalMessage()
    {
        if (_busy || DateTime.UtcNow >= _localMessageUntil) return;
        _localMessageUntil = DateTime.MinValue;
        StatusText.Text = "";
    }

    public void BringToFront()
    {
        Topmost = true;
        Activate();
        var h = new WindowInteropHelper(this).Handle;
        if (h != IntPtr.Zero) SetForegroundWindow(h);
        EnsureFieldFocused();
    }

    private async void OnSignIn(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var user = UserBox.Text.Trim();
        var pass = PassBox.Password;
        if (user.Length == 0 || pass.Length == 0) { ShowLocalMessage("Enter your username and password."); return; }
        _busy = true;
        Form.IsEnabled = false;
        StatusText.Text = "Signing in…";
        var success = false;
        try
        {
            var resp = await _app.SignInAsync(user, pass);
            _busy = false;
            PassBox.Clear(); // before showing the message, so clearing it doesn't count as "typing"
            if (resp is null) ShowLocalMessage("Can't reach the kiosk service. Please ask the front desk.");
            else if (!resp.Ok) ShowLocalMessage(resp.Message ?? "Sign-in failed.");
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
