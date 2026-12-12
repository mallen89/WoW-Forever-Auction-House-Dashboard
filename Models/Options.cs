namespace WoWForeverAh.Models;

/// <summary>Bound from the "Umbral" configuration section.</summary>
public sealed class UmbralOptions
{
    public string BaseUrl { get; set; } = "https://umbralmarket.com/api/forever/v1";
    public string UserAgent { get; set; } = "WoW-Forever-AH-Dashboard/1.0";
}

/// <summary>Bound from the "Ah" configuration section.</summary>
public sealed class AhOptions
{
    public string Region { get; set; } = "us";

    /// <summary>Realm-type set letters to poll (A–E). Set B = PvE, A = PvP, D = RP, E = RP-PvP.</summary>
    public string[] Sets { get; set; } = { "B" };

    /// <summary>House used when the caller does not pick one (default: US PvE Horde).</summary>
    public int DefaultHouse { get; set; } = 114;

    /// <summary>SQLite file, relative to the content root.</summary>
    public string DbPath { get; set; } = "data/ah.sqlite";

    public int PollMinutes { get; set; } = 60;

    public RaidWindowOptions RaidWindow { get; set; } = new();
}

/// <summary>Peak raid hours (local to the viewer's browser) used for chart shading.</summary>
public sealed class RaidWindowOptions
{
    public int StartHour { get; set; } = 18;
    public int EndHour { get; set; } = 23;
}