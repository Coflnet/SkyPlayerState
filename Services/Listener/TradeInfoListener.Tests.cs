using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class TradeInfoListenerTests
{
    [Test]
    public void HoverShowsNameAndLore()
    {
        var item = new Item { Tag = "HYPERION", ItemName = "§6Hyperion", Description = "§7Damage: §c+260\n§6§lLEGENDARY SWORD" };

        TradeInfoListener.Hover(item).Should().Be("§6Hyperion\n§7Damage: §c+260\n§6§lLEGENDARY SWORD\n\n§7Click to open on website");
    }

    [Test]
    public void UntaggedCoinsHaveNoWebsitePrompt()
    {
        TradeInfoListener.Hover(new Item { ItemName = "§61,000 coins" }).Should().Be("§61,000 coins");
    }

    [Test]
    public void HoverWithoutLoreKeepsName()
    {
        TradeInfoListener.Hover(new Item { Tag = "RAW_BEEF", ItemName = "§fRaw Beef" }).Should().Be("§fRaw Beef\n\n§7Click to open on website");
    }
}
