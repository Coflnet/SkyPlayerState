using System.Text.Json.Serialization;

namespace Coflnet.Sky.PlayerState.Models;

/// <summary>
/// Authoritative list of achievements a player can unlock. This is the single source of truth:
/// it is exposed on the API and generated into the mod client (SkyModCommands) via openapi-generator,
/// so the two services cannot drift apart unnoticed - removing/renaming a value here breaks the mod build.
///
/// The mod maps these to displayable "emblems"; that presentation is purely a mod concern.
///
/// Serialized as its name (string) on the HTTP API for readable, stable client enums. The explicit
/// numeric values are what MessagePack persists in the player state, so never reuse or reorder them.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Achievement
{
    /// <summary>Created the first lowball offer.</summary>
    FirstLowball = 1,
    /// <summary>Closed the first profitable bazaar flip.</summary>
    BazaarFlipProfit = 2,
    /// <summary>Closed a bazaar flip at a loss.</summary>
    BazaarFlipLoss = 3,
    /// <summary>Landed a single bazaar flip worth 100M+ coins of profit.</summary>
    Whale = 4,
    /// <summary>Closed a Bazaar flip between midnight and 04:00 UTC.</summary>
    NightOwl = 5,
    /// <summary>Sold an auction flip at a profit after holding it for at least seven days.</summary>
    DiamondHands = 6,
    /// <summary>Collected 50 or more different item kinds in one grinding session.</summary>
    Collector = 7,
    /// <summary>Collected more than 20,000 of a single item kind in one grinding session.</summary>
    Farmer = 8,
    Explorer = 9,
    Champion = 10,
    Researcher = 11,
    DeepPockets = 12,
    DeepPocketsTenBillion = 13,
    DeepPocketsFiftyBillion = 14,
    DungeonMaster = 15,
    FullCircle = 16,
    LowballsTen = 17,
    LowballsFifty = 18,
    LowballsTwoHundred = 19,
}
