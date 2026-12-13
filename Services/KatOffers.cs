using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using StackExchange.Redis;

namespace Coflnet.Sky.PlayerState.Services;

public record KatPrice(string ItemTag, string BaseRarity, int Cost, Dictionary<string, int> Materials, DateTime ObservedAt);

/// <summary>Check the actual Hire Kat quote against a base recipe. Never infer a base fee from a temporary modifier.</summary>
public class KatOffers(IConnectionMultiplexer redis, IMenuSampleStore menus, Crafts.Client.Api.IKatApi kat,
    IHttpClientFactory clients, ILogger<KatOffers> logger) : BackgroundService
{
    internal const string Gate = "kat:wiki:v1:daily";
    private const string Prices = "kat:prices:v1";
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    private static bool Recent(DateTime observed, DateTime now) => observed <= now && now - observed < Day * 7;

    public static async Task<List<KatPrice>> Read(IConnectionMultiplexer redis)
    {
        var values = await redis.GetDatabase().HashValuesAsync(Prices);
        return values.Select(v => JsonConvert.DeserializeObject<KatPrice>(v.ToString())!)
            .Where(p => Recent(p.ObservedAt, DateTime.UtcNow)).ToList();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromHours(1);
            try
            {
                var db = redis.GetDatabase();
                if (await db.KeyTimeToLiveAsync(Gate) is { } ttl)
                    delay = ttl + TimeSpan.FromSeconds(1);
                else if (await Refresh(db, DateTime.UtcNow, stoppingToken))
                    delay = Day;
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(e, "Keeping previously verified Kat prices");
            }
            await Task.Delay(delay, stoppingToken);
        }
    }

    internal async Task<bool> Refresh(IDatabase db, DateTime now, CancellationToken token)
    {
        var keys = await db.HashKeysAsync(RedisMenuSampleStore.KatIndex);
        if (keys.Length == 0)
            return false;
        // Only query public pet names from the recipe catalog. Never forward a player's menu contents.
        var recipes = await kat.GetUpgradeDataAsync(0, token);
        var names = recipes.Select(r => $"{MenuSamplerListener.KatPrefix}{r.ItemTag} {r.BaseRarity}")
            .Intersect(keys.Select(k => k.ToString())).ToArray();
        if (names.Length == 0)
            return false;
        var samples = await menus.GetMany(names);
        var recent = samples.Values.SelectMany(s => s).Where(s => Recent(s.SampledAt, now))
            .GroupBy(s => s.Title).Select(g => g.MaxBy(s => s.SampledAt)!).ToList();
        if (recent.Count == 0)
            return false;

        // MediaWiki accepts up to 50 titles in one anonymous query. Rotate larger sets daily.
        var pets = recent.Select(s => Page(s.Title)).Distinct().Order().ToList();
        var start = DateOnly.FromDateTime(now).DayNumber * 50 % pets.Count;
        var titles = string.Join('|', pets.Skip(start).Concat(pets.Take(start)).Take(50));
        if (!await db.StringSetAsync(Gate, "1", Day, When.NotExists))
            return false;
        var client = clients.CreateClient(nameof(KatOffers));
        const string query = "https://hypixelskyblock.minecraft.wiki/api.php?action=query&format=json&formatversion=2&prop=revisions&rvprop=content&rvslots=main&titles=";
        var json = await client.GetStringAsync(query + Uri.EscapeDataString(titles), token);
        var pages = ((JArray)JObject.Parse(json)["query"]!["pages"]!).OfType<JObject>()
            .ToDictionary(p => (string)p["title"]!, p => (string?)p.SelectToken("revisions[0].slots.main.content"));
        var updates = new List<HashEntry>();
        foreach (var sample in recent)
        {
            if (pages.GetValueOrDefault(Page(sample.Title)) is not { } text || Match(sample, text) is not { } price)
                continue;
            updates.Add(new HashEntry(sample.Title, JsonConvert.SerializeObject(price)));
        }
        if (updates.Count > 0)
            await db.HashSetAsync(Prices, updates.ToArray());
        logger.LogInformation("Verified {Count} of {Total} recent Kat offers", updates.Count, recent.Count);
        return true;
    }

    private static string Page(string key)
    {
        var type = key[MenuSamplerListener.KatPrefix.Length..].Split(' ')[0][4..];
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(type.ToLowerInvariant().Replace('_', ' ')) + " Pet";
    }

    internal static KatPrice? Match(MenuSample sample, string page)
    {
        var key = sample.Title[MenuSamplerListener.KatPrefix.Length..].Split(' ');
        var pet = sample.Items.FirstOrDefault(i => i.Slot == 13);
        var button = sample.Items.FirstOrDefault(i => i.Slot == 22);
        if (pet?.Tag != key[0] || MenuTitleNormalizer.StripColors(button?.Name ?? "").Trim() != "Hire Kat")
            return null;
        var name = MenuTitleNormalizer.StripColors(pet!.Name ?? "");
        if (!int.TryParse(Regex.Match(name, @"^\[Lvl (\d+)\]").Groups[1].Value, out var level) || level is < 1 or > 100)
            return null;
        var lore = MenuTitleNormalizer.StripColors(button!.Description ?? "").Replace("\r", "");
        var block = Regex.Match(lore, @"(?im)^Cost:? *\n(?<items>[^\n]+(?:\n[^\n]+)*)\n\n");
        if (!block.Success)
            return null;
        var lines = Regex.Replace(block.Groups["items"].Value, @"(?m)^- ", "");
        var costs = RecipeUpdate.ReadCosts("Cost\n" + lines);
        if (costs.Count != lines.Split('\n').Length || costs.Count == 0)
            return null;
        if (!costs.Remove("Coins", out var paid))
            costs.Remove("coins", out paid);

        var table = Regex.Match(page, @"(?is)\{\{Kat Cost table\s*\|([^{}]+)\}\}").Groups[1].Value;
        var tier = key[1].ToLowerInvariant();
        string Field(string field) => Regex.Match(table, $@"(?i)(?:^|\|)\s*{field}_(?:{tier}|{tier[0]})\s*=([^|]*)").Groups[1].Value.Trim();
        var fee = Field("cost").Replace(",", "").ToLowerInvariant();
        var scale = fee.EndsWith('k') ? 1000 : fee.EndsWith('m') ? 1000000 : 1;
        if (!decimal.TryParse(fee.TrimEnd('k', 'm'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            || value > int.MaxValue / scale || value * scale != decimal.Truncate(value * scale))
            return null;
        int coins = (int)(value * scale);
        if (Math.Abs(coins * (1000L - 3L * level) / 1000m - paid) >= 1)
            return null;

        var matched = new Dictionary<string, int>();
        var materials = Field("mats");
        if (materials.Length == 0)
            return null;
        if (!materials.Equals("n/a", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var line in materials.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.TrimStart('*', ' ').Split(',', 2, StringSplitOptions.TrimEntries);
                if (parts.Length != 2 || !int.TryParse(parts[1], out var amount) || amount <= 0
                    || !costs.Remove(parts[0], out var seen) || seen != amount)
                    return null;
                matched.Add(parts[0], amount);
            }
        }
        if (costs.Count != 0)
            return null;
        return new KatPrice(key[0], key[1], coins, matched, sample.SampledAt);
    }
}
