using System.Diagnostics;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using Nexus.Domain;

namespace Nexus.App;

/// <summary>One card: a thing that NEXUS does, or somebody who benefits. <see cref="Need"/> is what this person says.</summary>
public sealed record AboutCard(string Glyph, string Title, string? Need, string Text, PageId? Page, string? PageTitle);

/// <summary>Explains the program to the user and to anybody it is shown to. The texts are in guide.json, and what does not exist yet stands apart.</summary>
public sealed partial class AboutVm : PageVm
{
    const string Project = "https://github.com/mohamedN2018/NEXUS";
    readonly string[] _intro = Guide.Texts("about", "intro");

    public AboutVm(ShellVm shell) : base(shell, "About NEXUS", "\uE946")
    {
        Next = [Card("next-adapters", "\uE968"), Card("next-router", "\uE704"), Card("next-gateway", "\uE88A"), Card("next-many", "\uE977"), Card("next-base", "\uE90F")];
        Not = Guide.Texts("about", "not");
    }

    public string Headline => _intro[0];
    public string Why => _intro[1];
    public string Version => $"NEXUS {ShellVm.Version}";
    // Read when the page is shown, because the titles belong to pages that are made after this one.
    public IReadOnlyList<AboutCard> Does => field ??= [Card("does-see", "\uE7B3", PageId.Talks), Card("does-decide", "\uE8FB", PageId.Firewall), Card("does-protect", "\uEA18", PageId.Blocklists), Card("does-speed", "\uEC4A", PageId.Activity)];
    public IReadOnlyList<AboutCard> Who => field ??=
    [
        Card("who-home", "\uE80F", PageId.Activity), Card("who-data", "\uE9F9", PageId.Usage), Card("who-game", "\uE7FC", PageId.Gaming), Card("who-work", "\uE821", PageId.Modes),
        Card("who-privacy", "\uE72E", PageId.Talks), Card("who-shop", "\uE719", PageId.Firewall), Card("who-it", "\uE90F", PageId.NetTools),
    ];
    public IReadOnlyList<string> Not { get; }
    public IReadOnlyList<AboutCard> Next { get; }

    AboutCard Card(string id, string glyph, PageId? page = null)
    {
        var t = Guide.Texts("about", id);
        return new(glyph, t[0], t.Length > 2 ? t[1] : null, t[^1], page, page is { } p ? Shell.Pages[(int)p].Title : null);
    }

    [RelayCommand] void Open(AboutCard card) { if (card.Page is { } p) Shell.OpenPage(p); }
    [RelayCommand] void OpenProject() { using var _ = Process.Start(new ProcessStartInfo(Project) { UseShellExecute = true }); }
    [RelayCommand] void Copy()
    {
        try { Clipboard.SetText(AsText()); Info = Loc.T("Copied."); }
        catch (System.Runtime.InteropServices.COMException) { Error = Loc.T("The clipboard is in use. Try again."); }
    }

    /// <summary>The whole page as plain text, for a message to somebody.</summary>
    public string AsText()
    {
        var b = new StringBuilder().AppendLine("NEXUS").AppendLine(Headline).AppendLine(Why);
        void Part(string title, IEnumerable<string> lines) { b.AppendLine().AppendLine(Loc.T(title)); foreach (var l in lines) b.Append("• ").AppendLine(l); }
        Part("What it does", Does.Select(c => $"{c.Title}: {c.Text}"));
        Part("Who benefits from it", Who.Select(c => $"{c.Title}: {c.Need} {c.Text}"));
        Part("What it does not do", Not);
        Part("What comes next", Next.Select(c => $"{c.Title}: {c.Text}").Prepend(Loc.T("Planned, in this order. Not finished, and without dates.")));
        return b.AppendLine().Append(Project).ToString();
    }
}
