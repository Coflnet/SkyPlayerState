using System;
using System.Text.Json;

namespace Coflnet.Sky.PlayerState.Recommendations.Push;

/// <summary>
/// Hand-written mirror of SkyBackendForFrontend <c>Services/ModUserChannel.cs</c> (the per-user mod channel on the
/// events Redis), which SkyUserState cannot reference. Only the "focus changed" message is sent from here, and it
/// carries nothing but the revision: the mod service then reads the snapshot through the focus GET. Pinned by
/// <c>ModUserChannelContract.Tests.cs</c> here and by <c>ModUserChannel.Tests.cs</c> in SkyBackendForFrontend; change
/// both together.
/// </summary>
public static class ModUserChannelContract
{
    /// <summary>Same value as <c>ModUserChannel.FocusChangedKind</c>.</summary>
    public const string FocusChangedKind = "focusChanged";

    /// <summary>Same as <c>ModUserChannel.Channel</c>.</summary>
    public static string Channel(string userId) => $"mod:user:{userId}";

    /// <summary>
    /// The message: camelCase like <c>ModUserChannel.Serialize</c>. <c>minecraftUuid</c> (32 hex digits) limits it to
    /// sessions of that Minecraft account, since the focus is per player and a user may have several.
    /// </summary>
    public static string FocusChanged(long revision, Guid minecraftUuid)
        => JsonSerializer.Serialize(new FocusChangedMessage(FocusChangedKind, minecraftUuid.ToString("N"), revision));

    private sealed record FocusChangedMessage(
        [property: System.Text.Json.Serialization.JsonPropertyName("kind")] string Kind,
        [property: System.Text.Json.Serialization.JsonPropertyName("minecraftUuid")] string MinecraftUuid,
        [property: System.Text.Json.Serialization.JsonPropertyName("revision")] long Revision);
}
