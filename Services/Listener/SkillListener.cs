using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.Core;

namespace Coflnet.Sky.PlayerState.Services;

public class SkillListener : UpdateListener
{
    public override async Task Process(UpdateArgs args)
    {
        if (args.msg.Chest?.Name != "Your Skills")
            return;
        var receivedAt = args.msg.ReceivedAt;
        if (receivedAt != default && args.currentState.DataReceivedAt?.TryGetValue(ReceivedAtGuard.Skills, out var savedAt) == true && receivedAt < savedAt)
            return;
        var skills = ParseSkills(args.msg.Chest.Items);
        if (skills.Count == 0)
            return;

        await args.GetService<SkillService>().StoreSkills(args.currentState.McInfo.Uuid, skills);
        // The state lock is held for this listener. A failed batch must leave the guard ready for a retry.
        ReceivedAtGuard.TryClaim(args, ReceivedAtGuard.Skills);
    }

    public System.Collections.Generic.List<SkillService.Skill> ParseSkills(System.Collections.Generic.List<Models.Item> items)
    {
        return items.Skip(2 * 9).Take(2 * 9).Where(i => !string.IsNullOrWhiteSpace(i.ItemName)).Select(i => ParseSkill(i)).ToList();
    }

    private SkillService.Skill ParseSkill(Models.Item item)
    {
        var parts = item.ItemName.Split(' ');
        if (parts.Length < 2)
            return new SkillService.Skill() { Name = item.ItemName.Replace("§a", ""), Level = 0 };
        var level = Roman.From(parts.Last());
        var name = string.Join(' ', parts.Take(parts.Length - 1)).Replace("§a", "");
        return new() { Name = name, Level = level };
    }
}
