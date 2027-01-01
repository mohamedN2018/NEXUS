namespace Nexus.Domain;

/// <summary>
/// The pages of the window by name, so that a finding of the service can lead to the page that changes it. The order of the
/// menu is something else. Values are used by "--page" and stay as they are: new pages get new values at the end.
/// </summary>
public enum PageId
{
    Overview = 0,
    Connections = 1,
    Apps = 2,
    Sites = 3,
    Smart = 4,
    Vpn = 5,
    Dns = 6,
    Firewall = 7,
    Lan = 8,
    History = 9,
    Settings = 10,
    Usage = 11,
    Traffic = 12,
    VpnOnly = 13,
    Requests = 14,
    Gaming = 15,
    RouteLab = 16,
    Privacy = 17,
    Security = 18,
    Exposure = 19,
    Blocklists = 20,
    Advice = 21,
    Countries = 22,
    Talks = 23,
    Modes = 24,
    Activity = 25,
    NetTools = 26,
    About = 27,
}
