using System;
using System.Collections.Generic;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Coins mobs drop on a kill go straight to the purse and leave no item, so mob grinds missed them (Ghosts in The Mist: about
/// 7M/h claimed, batch 4 audit). The listener books purse gains in the zones of these tasks as <see cref="PseudoItems.PURSE_GAIN"/>
/// and signs of any other coin source as <see cref="PseudoItems.COIN_SOURCE"/> (Services.KillCoinTracker). The fold turns the
/// purse gains into <see cref="PseudoItems.KILL_COINS"/> (1 coin each) only for a period of one of these tasks that shows
/// no other coin source and no purchase: when unsure, nothing counts. Every other task drops both evidence tags.
/// <para>
/// The set: grinds whose time is spent killing regular mobs that drop coins. The Ghost and Zealot grinds (with and without
/// shards), the slayers that are fought as mob grinds between bosses (Revenant, Sven, Tarantula, Voidgloom, Blaze) and the
/// Golden Ghoul grind. Left out on purpose: the Galatea hunting mobs and boss kill tasks (short boss fights, unverified coin
/// drops), the mining zone mobs (Star Sentry, Automaton, Xyz, Goblins: their sessions mix with mining) and the hidden
/// Crimson Isle catch-all.
/// </para>
/// </summary>
public static class KillCoins
{
    /// <summary>The tasks whose periods count kill coins, see the class doc for the choice.</summary>
    internal static readonly IReadOnlyList<MethodTask> Tasks =
    [
        new GhostMistTask(), new GhostHuntingTask(), new ZealotsFdTask(), new ZealotHuntingTask(),
        new RevenantSlayerTask(), new SvenSlayerTask(), new TarantulaSlayerTask(), new TarantulaSlayerCrimsonIsleTask(),
        new T4VoidgloomsTask(), new T4VoidgloomsFdTask(), new BlazeSlayerTask(), new GoldenGhoulTask()
    ];

    /// <summary>
    /// The scoreboard zones where the <see cref="Tasks"/> kill mobs. Listed instead of taken from the task locations: those
    /// also name whole islands ("Crimson Isle", "Dwarven Mines", "The End" as island key) and towns with shops, bank and bazaar
    /// (Dragontail), where a purse gain is mostly something else.
    /// </summary>
    private static readonly HashSet<string> GrindZones = new(StringComparer.OrdinalIgnoreCase)
    {
        "The Mist",
        "The End", "Dragon's Nest", "Void Sepulture", "Zealot Bruiser Hideout",
        "Graveyard", "Crypts",
        "Howling Cave", "Soul Cave", "Spirit Cave", "Restless Cave",
        "Spider's Den", "Spider Mound", "Arachne's Burrow", "Arachne's Sanctuary",
        "Burning Desert", "Smoldering Tomb", "The Wasteland", "Stronghold"
    };

    private static readonly HashSet<Type> TaskTypes = Tasks.Select(t => t.GetType()).ToHashSet();

    /// <summary>True when <paramref name="task"/> counts the kill coins of its periods.</summary>
    public static bool CountsFor(MethodTask? task) => task != null && TaskTypes.Contains(task.GetType());

    /// <summary>True when <paramref name="location"/> is a mob zone of the <see cref="Tasks"/>: only there purse gains are booked.</summary>
    public static bool IsGrindZone(string? location)
        => !string.IsNullOrWhiteSpace(location) && GrindZones.Contains(location.Trim());

    /// <summary>
    /// True when the period's items show a coin source other than kills: <see cref="PseudoItems.COIN_SOURCE"/> or a
    /// bazaar or auction purchase (the trade around it may have paid coins into the purse).
    /// </summary>
    public static bool HasOtherCoinSource(IReadOnlyDictionary<string, int> itemsCollected)
        => itemsCollected.Any(e => e.Value > 0 && (e.Key == PseudoItems.COIN_SOURCE || PseudoItems.IsPurchase(e.Key)));

    /// <summary>
    /// Replaces the kill coin evidence in <paramref name="owned"/> (the filtered items of a period): a period of a kill coin
    /// task without another coin source keeps its <see cref="PseudoItems.PURSE_GAIN"/> as <see cref="PseudoItems.KILL_COINS"/>,
    /// every other period drops it. <paramref name="itemsCollected"/> are the period's raw items (the purchase evidence is
    /// already filtered out of <paramref name="owned"/>).
    /// </summary>
    public static void Apply(Dictionary<string, int> owned, IReadOnlyDictionary<string, int> itemsCollected, MethodTask? task)
    {
        owned.Remove(PseudoItems.COIN_SOURCE);
        if (!owned.Remove(PseudoItems.PURSE_GAIN, out var purseGain) || purseGain <= 0)
            return;
        if (!CountsFor(task) || HasOtherCoinSource(itemsCollected))
            return;
        ItemCountMath.Add(owned, PseudoItems.KILL_COINS, purseGain);
    }

    /// <summary>
    /// Drops the kill coin evidence when the period holds nothing else: purse gains alone are no grind (and no stored period
    /// should come from them), a coin source alone says nothing.
    /// </summary>
    public static void DropLoneEvidence(Dictionary<string, int> collected)
    {
        if (collected.Count == 0 || collected.Keys.Any(k => k != PseudoItems.PURSE_GAIN && k != PseudoItems.COIN_SOURCE))
            return;
        collected.Remove(PseudoItems.PURSE_GAIN);
        collected.Remove(PseudoItems.COIN_SOURCE);
    }
}
