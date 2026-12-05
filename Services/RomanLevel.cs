using System.Linq;
using Coflnet.Sky.Core;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Parses the level word at the end of a menu item name. <see cref="Roman.From"/> throws for any
/// character that is not a roman digit, which would fail the whole update for a name without a level.
/// </summary>
internal static class RomanLevel
{
    public static bool TryParse(string text, out int level)
    {
        level = 0;
        if (string.IsNullOrEmpty(text))
            return false;
        if (!int.TryParse(text, out _) && !text.All(Roman.RomanNumberDictionary.ContainsKey))
            return false;
        level = Roman.From(text);
        return true;
    }
}
