using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.App;

public sealed record UiPrefs(bool Arabic, bool Light)
{
    static string File => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NEXUS", "ui.json");
    public static UiPrefs Load()
    {
        try { return JsonSerializer.Deserialize<UiPrefs>(System.IO.File.ReadAllText(File))!; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar", false); }
    }
    public void Save() { Directory.CreateDirectory(Path.GetDirectoryName(File)!); System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this)); }
}

static class Startup
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static bool Enabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("NEXUS") is not null; }
        set { using var k = Registry.CurrentUser.CreateSubKey(Key); if (value) k.SetValue("NEXUS", $"\"{Environment.ProcessPath}\" --tray"); else k.DeleteValue("NEXUS", false); }
    }
}

public sealed partial class ShellVm : ObservableObject
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    bool _loading;

    public NexusClient Client { get; }
    public UiPrefs Prefs { get; private set; }
    public IReadOnlyList<PageVm> Pages { get; }
    public bool LanConfirmed { get; set; }
    public event Action? LookChanged;
    [ObservableProperty] PageVm _current;
    [ObservableProperty] bool _connected;
    [ObservableProperty] DashboardSnapshot? _snap;

    public ShellVm(NexusClient client, UiPrefs prefs, int page)
    {
        (Client, Prefs) = (client, prefs);
        Pages = [new DashboardVm(this), new MonitorVm(this), new AppsVm(this), new SitesVm(this), new SmartVm(this), new VpnVm(this), new DnsVm(this), new FirewallVm(this), new LanVm(this), new HistoryVm(this), new SettingsVm(this)];
        _current = Pages[Math.Clamp(page, 0, Pages.Count - 1)];
        _connected = client.Connected;
        client.ConnectionChanged += OnConnection;
        client.Snapshot += OnSnapshot;
        _timer.Tick += async (_, _) => await Guard(Current.TickAsync);
        if (_connected) _ = Guard(Current.LoadAsync);
    }

    void OnConnection(bool c) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { Connected = c; if (!c) Snap = null; else _ = Guard(Current.LoadAsync); });
    void OnSnapshot(DashboardSnapshot s) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Snap = s);
    partial void OnCurrentChanged(PageVm value) => _ = Guard(value.LoadAsync);

    /// <summary>Data is requested only while the window is visible.</summary>
    public bool Visible { set { if (value) { _timer.Start(); if (Connected) _ = Guard(Current.LoadAsync); } else _timer.Stop(); } }

    async Task Guard(Func<Task> f)
    {
        if (_loading || !Client.Connected) return;
        _loading = true;
        try { await f(); }
        catch (NexusException e) { Current.Error = e.Message; }
        finally { _loading = false; }
    }

    public void OpenFix(string host) { var p = Pages.OfType<SmartVm>().First(); p.Host = host; Current = p; p.FixCommand.Execute(null); }
    public void SetLook(bool arabic, bool light) { Prefs = new UiPrefs(arabic, light); Prefs.Save(); LookChanged?.Invoke(); }
    [RelayCommand] void Go(PageVm p) => Current = p;
    public void Detach() { _timer.Stop(); Client.ConnectionChanged -= OnConnection; Client.Snapshot -= OnSnapshot; }
}
