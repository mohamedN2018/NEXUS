using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Browser;

namespace Nexus.App;

public sealed record AnswerChoice(AnswerFor For, string Name) { public override string ToString() => Name; }

/// <summary>The programs that wait for a yes or no, one after the other. The question itself is asked by a small window of its own.</summary>
public sealed partial class AskVm : ObservableObject
{
    readonly Func<AnswerRequest, Task> _answer;
    readonly HashSet<string> _later = new(StringComparer.OrdinalIgnoreCase);
    IReadOnlyList<ConnectionQuestion> _all = [];
    public AskVm(Func<AnswerRequest, Task> answer) { _answer = answer; _duration = Durations[0]; }

    public static IReadOnlyList<AnswerChoice> Choices => [new(AnswerFor.Always, Loc.T("Always")), new(AnswerFor.Hour, Loc.T("For one hour")), new(AnswerFor.Run, Loc.T("Until the program closes"))];
    public IReadOnlyList<AnswerChoice> Durations { get; } = Choices;
    [ObservableProperty] AnswerChoice _duration;
    [ObservableProperty] ConnectionQuestion? _question;
    [ObservableProperty] string? _error;
    [ObservableProperty] bool _busy;
    /// <summary>False for a moment after a new question came up, so that a click meant for something else does not answer it.</summary>
    [ObservableProperty] bool _ready;

    public string Name => Question?.Name ?? "";
    public string File => Question?.Path ?? "";
    public string Publisher => Question?.Publisher ?? Loc.T("Unknown. The file has no valid signature.");
    public bool Signed => Question?.Publisher is not null;
    public string Target => Question is { } q ? q.Domain ?? q.Address : "";
    public string Place
    {
        get
        {
            if (Question is not { } q || GeoIp.Default.Find(q.Address) is not { } g) return "—";
            var parts = new[] { g.Local ? Loc.T("Local network") : g.Country is { } c ? GeoIp.Name(c, Loc.IsArabic) : null, g.Owner }.Where(p => p is { Length: > 0 });
            return string.Join(" · ", parts) is { Length: > 0 } t ? t : "—";
        }
    }
    public bool Changed => Question?.Changed == true;
    public string? More => _all.Count(q => !_later.Contains(q.Path)) is var n && n > 1 ? Loc.T("{0} more programs wait.").Replace("{0}", (n - 1).ToString(CultureInfo.InvariantCulture)) : null;
    public ImageSource? Icon => Question is { } q ? IconOf(q.Path) : null;

    /// <summary>Asked by the window that shows the question.</summary>
    public bool Wanted => Question is not null;

    public void Update(IReadOnlyList<ConnectionQuestion> all)
    {
        _all = all;
        _later.IntersectWith(all.Select(q => q.Path));
        var next = all.FirstOrDefault(q => Question is { } now && q.Path.Equals(now.Path, StringComparison.OrdinalIgnoreCase) && !_later.Contains(q.Path)) ?? all.FirstOrDefault(q => !_later.Contains(q.Path));
        if (next?.Path != Question?.Path) { Question = next; Error = null; Duration = Durations[0]; _ = ArmAsync(); }
        OnPropertyChanged(nameof(More));
    }
    async Task ArmAsync() { Ready = false; await Task.Delay(700); Ready = true; }
    /// <summary>Everything that was put off is asked again.</summary>
    public void ShowAll() { _later.Clear(); Update(_all); }

    partial void OnQuestionChanged(ConnectionQuestion? value) { foreach (var p in new[] { nameof(Name), nameof(File), nameof(Publisher), nameof(Signed), nameof(Target), nameof(Place), nameof(Changed), nameof(Icon), nameof(Wanted) }) OnPropertyChanged(p); }

    async Task Answer(bool allow)
    {
        if (Question is not { } q || Busy || !Ready) return;
        (Busy, Error) = (true, null);
        try { await _answer(new AnswerRequest(q.Path, allow, Duration.For)); Update([.. _all.Where(x => x.Path != q.Path)]); }
        catch (NexusException e) { Error = e.Message; }
        finally { Busy = false; }
    }
    [RelayCommand] Task Allow() => Answer(true);
    [RelayCommand] Task Block() => Answer(false);
    /// <summary>The program stays blocked, and the question stays in the list on the page Firewall.</summary>
    [RelayCommand] void Later() { if (Question is { } q) { _later.Add(q.Path); Update(_all); } }

    static ImageSource? IconOf(string path)
    {
        try
        {
            using var i = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (i is null) return null;
            var b = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(i.Handle, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            b.Freeze();
            return b;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return null; }
    }

    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    /// <summary>A game or a film fills the screen, or a presentation runs. A question would disturb there; it waits.</summary>
    public static bool FullScreen => SHQueryUserNotificationState(out int s) == 0 && s is 2 or 3 or 4;
}
