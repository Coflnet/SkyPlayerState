using System.Collections.Generic;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class AttributeMenuListenerTests
{
    [Test]
    public async Task ShardWithoutRomanLevelIsSkipped()
    {
        var args = new UpdateArgs
        {
            msg = new UpdateMessage
            {
                Chest = new ChestView
                {
                    Name = "Attribute Menu",
                    Items = new List<Item>
                    {
                        new Item { ItemName = "§9Glacite Walker III", Description = "§7Enabled: §aYes" },
                        new Item { ItemName = "§9Locked", Description = "§7Enabled: §cNo" },
                        new Item { ItemName = "§9Mana Pool Locked", Description = "§7Enabled: §cNo" }
                    }
                }
            },
            currentState = new StateObject()
        };

        await new AttributeMenuListener().Process(args);

        args.currentState.ExtractedInfo.AttributeLevel.Should().BeEquivalentTo(new Dictionary<string, int> { ["Glacite Walker"] = 3 });
    }
}
