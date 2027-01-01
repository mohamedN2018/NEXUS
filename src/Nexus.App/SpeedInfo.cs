using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Browser;

namespace Nexus.App;

/// <summary>A line of the information beside the table. Numbers, paths and names of files read from left to right.</summary>
public sealed record InfoLine(string Name, string Value, bool Plain = false);

/// <summary>What is known about the chosen row, and its rules, beside the table of the live speed.</summary>
public sealed partial class ActivityVm
{
    string? _describedFile;
    FileVersionInfo? _file;
    [ObservableProperty] IReadOnlyList<InfoLine> _facts = [];
    [ObservableProperty] string _infoKind = "";
    [ObservableProperty] string _accessText = "", _accessAction = "";
    [ObservableProperty] bool _accessOpen = true;
    [ObservableProperty] string _allowanceText = "";
    public bool HasFile => Selected?.Path is not null;
    public bool IsFull => Selected?.Rule?.Exempt == true;

    /// <summary>What the file says about itself was written by whoever made it, so it is a hint and no proof.</summary>
    static FileVersionInfo? Read(string? path)
    {
        if (!AppIcon.Readable(path)) return null;
        try { return FileVersionInfo.GetVersionInfo(path!); } catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    void Describe()
    {
        OnPropertyChanged(nameof(HasFile));
        OnPropertyChanged(nameof(IsFull));
        if (Selected is not { } r) { Facts = []; return; }
        if (r.Path != _describedFile) (_describedFile, _file) = (r.Path, Read(r.Path));
        var app = _apps.FirstOrDefault(a => r.Path is not null && a.ExecutablePath == r.Path || a.Key == r.Key);
        InfoKind = r.IsPc ? Loc.T("This PC") : r.IsProgram ? Loc.T("Program") : Loc.T("Connection");
        string Count(int n) => n.ToString(CultureInfo.InvariantCulture);
        InfoLine?[] lines = r switch
        {
            { IsPc: true } =>
            [
                new(Loc.T("Programs"), Count(_apps.Count)), new(Loc.T("Connections"), Count(_connections.Count)),
                new(Loc.T("Line, download"), Status?.LinkDownBps is { } d ? SpeedText.Show(d, Unit.Value) : Loc.T("Not set")), new(Loc.T("Line, upload"), Status?.LinkUpBps is { } u ? SpeedText.Show(u, Unit.Value) : Loc.T("Not set")),
            ],
            { Connection: { } c } =>
            [
                new(Loc.T("Program"), r.Name, true), c.Domain is { } name ? new(Loc.T("Site"), name, true) : null, new(Loc.T("Address"), $"{c.RemoteAddress}:{c.RemotePort}", true), new(Loc.T("Protocol"), c.Protocol.ToString().ToUpperInvariant(), true),
                Place(c) is { } place ? new(Loc.T("Country"), place) : null, GeoIp.Default.Find(c.RemoteAddress)?.Owner is { } owner ? new(Loc.T("Owner"), owner, true) : null,
                new(Loc.T("State"), Loc.T(c.State)), new(Loc.T("Process ID"), Count(c.ProcessId)),
            ],
            _ =>
            [
                Said(Loc.T("Product"), _file?.ProductName), Said(Loc.T("Version"), _file?.ProductVersion ?? _file?.FileVersion), Said(Loc.T("Maker"), _file?.CompanyName),
                new(Loc.T("Connections"), Count(r.Count)), app is null ? null : new(Loc.T("First seen"), app.FirstSeen.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)),
                r.Path is { } path ? new(Loc.T("Path"), path, true) : null,
            ],
        };
        var facts = lines.OfType<InfoLine>().ToList();
        if (!facts.SequenceEqual(Facts)) Facts = facts;
        var access = app?.Access ?? AppAccess.Allowed;
        (AccessText, AccessOpen, AccessAction) = (Loc.Name(access), access == AppAccess.Allowed, Loc.T(access == AppAccess.Allowed ? "Block" : "Allow"));
        AllowanceText = (r.IsPc || r.Path is not null) && Allowance(r.IsPc ? null : r.Path) is { } q ? $"{Ui.Bytes(q.Used)} / {Ui.Bytes(q.Policy.LimitBytes)}" : Loc.T("Not set");
        static InfoLine? Said(string name, string? value) => string.IsNullOrWhiteSpace(value) ? null : new(name, value.Trim(), true);
    }

    [RelayCommand] void OpenUsage() => Shell.OpenPage(PageId.Usage);
    [RelayCommand] void OpenTalks() => Shell.OpenPage(PageId.Talks);
    [RelayCommand] void OpenDetails() { if (_apps.FirstOrDefault(a => a.ExecutablePath is not null && a.ExecutablePath == Selected?.Path) is { } a) Shell.OpenProgram(a.Key); }
    [RelayCommand] void ShowFile() { if (Selected?.Path is { } p && File.Exists(p)) using (Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{p}\""))) { } else Error = Loc.T("The file is not there any more."); }
}
