using System.Threading.Tasks;

namespace Coflnet.Sky.PlayerState.Services;

public class RecentViewsUpdate : UpdateListener
{
    /// <summary>How many of the latest chest views are kept in <see cref="Models.StateObject.RecentViews"/>.</summary>
    public const int MaxRecentViews = 3;

    /// <inheritdoc/>
    public override Task Process(UpdateArgs args)
    {
        if (!ReceivedAtGuard.TryClaim(args, ReceivedAtGuard.RecentViews))
        {
            // keeps the views in order for the trade lookup and the item diff of the next update
            args.OutOfOrderView = true;
            return Task.CompletedTask;
        }
        var recentViews = args.currentState.RecentViews;
        recentViews.Enqueue(args.msg.Chest);
        while (recentViews.Count > MaxRecentViews)
            recentViews.TryDequeue(out _);

        return Task.CompletedTask;
    }
}
