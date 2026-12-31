using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;

namespace Drop;

/// Sony's own sign-in page in a private window, so the password is only ever typed there. Once someone is signed in, Grim takes the
/// sign-in cookie, exchanges it for the bot's keys and forgets the page.
/// From CrossParty (https://github.com/npanu420/CrossParty, MIT, see LICENSE.CrossParty.txt), changed for Grim.
internal sealed class PartySignInWindow
{
    private const string Page = "https://www.playstation.com/acct/management", CookieOf = "https://ca.account.sony.com/api/v1/ssocookie";
    private readonly PartyBot _bot;
    private readonly WebView2 _web = new();
    private readonly TextBlock _say = new() { Text = "Sign in with the bot's account, never your main one.", TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _done = new() { Content = "I'm signed in", IsEnabled = false };
    private readonly Window _window = new() { Title = "PlayStation sign-in" };
    private readonly CancellationTokenSource _closed = new();
    private static PartySignInWindow? _open;
    private DateTime _tried;
    private string _refused = "";
    private bool _busy;

    public static async Task ShowAsync(PartyBot bot)
    {
        if (_open is { } there) { there._window.Activate(); return; }
        _open = new PartySignInWindow(bot);
        try { await _open.BeginAsync(); }
        catch { _open?._window.Close(); throw; }
    }

    private PartySignInWindow(PartyBot bot)
    {
        _bot = bot;
        var bar = new Grid { Padding = new Thickness(16, 10, 16, 10), ColumnSpacing = 12 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_done, 1);
        bar.Children.Add(_say);
        bar.Children.Add(_done);
        var all = new Grid();
        all.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        all.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(bar, 1);
        all.Children.Add(_web);
        all.Children.Add(bar);
        _window.Content = all;
        _window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Grim.ico"));
        _window.AppWindow.Resize(new SizeInt32(900, 900));
        _window.Closed += (_, _) => { _closed.Cancel(); _open = null; _web.Close(); };
        _done.Click += async (_, _) => await TryAsync(asked: true);
    }

    private async Task BeginAsync()
    {
        _window.Activate();
        var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, AppPaths.File("WebView2"), new CoreWebView2EnvironmentOptions());
        var own = env.CreateCoreWebView2ControllerOptions();
        own.IsInPrivateModeEnabled = true;                       // nothing of the sign-in stays in Grim's browser data
        await _web.EnsureCoreWebView2Async(env, own);
        if (_closed.IsCancellationRequested) return;
        _web.CoreWebView2.NavigationCompleted += async (_, e) => { if (e.IsSuccess) { _done.IsEnabled = !_busy; await TryAsync(asked: false); } };
        _web.CoreWebView2.Navigate(Page);
    }

    /// Sony may set the cookie before two-step verification is done, so a refusal only means "not yet".
    private async Task TryAsync(bool asked)
    {
        if (_busy || _closed.IsCancellationRequested || !asked && DateTime.UtcNow - _tried < TimeSpan.FromSeconds(3)) return;
        _busy = true;
        _done.IsEnabled = false;
        try
        {
            var cookie = (await _web.CoreWebView2.CookieManager.GetCookiesAsync(CookieOf)).FirstOrDefault(c => c.Name == "npsso")?.Value;
            if (string.IsNullOrEmpty(cookie) || !asked && cookie == _refused)
            {
                if (asked) _say.Text = "Sony doesn't show a sign-in yet. Finish it on the page above first.";
                return;
            }
            _tried = DateTime.UtcNow;
            _refused = cookie;
            _say.Text = "Checking with Sony…";
            await _bot.SignInAsync(cookie, _closed.Token);
            _window.Close();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Quiet(ex);
            _say.Text = ex is PartyException { Status: 429 } ? ex.Message : ex is PartyException ? "Not signed in yet. Finish on the page above, then press “I'm signed in”." : "Sony can't be reached. Check the internet and try again.";
        }
        finally
        {
            _busy = false;
            if (!_closed.IsCancellationRequested) _done.IsEnabled = true;
        }
    }
}
