using System;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

public class UpdateArgs : IDisposable
{
    public UpdateMessage msg;
    public StateObject currentState;
    public IPlayerStateService stateService;
    /// <summary>
    /// Set by <see cref="RecentViewsUpdate"/> when this view is older than one already seen (a deferred upload arriving late).
    /// Listeners that compare this view to the previous one (item diffs, trades) must skip it, the views would be out of order.
    /// </summary>
    public bool OutOfOrderView { get; set; }
    private AsyncServiceScope? scope;


    /// <summary>
    /// Send message to user
    /// </summary>
    /// <param name="text"></param>
    /// <param name="clickAction"></param>
    public virtual void SendMessage(string text, string? clickAction = null, string? source = null)
        => SendMessage(text, clickAction, source, null);

    /// <summary>
    /// Send message to user with custom <paramref name="data"/>, e.g. <c>{ "hover": "..." }</c> to replace the in-game hover text
    /// </summary>
    public virtual void SendMessage(string text, string? clickAction, string? source, object? data)
    {
        stateService.TryExecuteInScope(async provider =>
        {
            var messageService = provider.GetRequiredService<EventBroker.Client.Api.IMessageApi>();
            provider.GetRequiredService<ILogger<UpdateArgs>>().LogInformation("Sending message to {uuid} {message}", currentState.McInfo.Uuid, text);
            await messageService.MessageSendUserIdPostAsync(currentState.McInfo.Uuid.ToString("N"), new()
            {
                Message = text,
                Data = data,
                SourceType = source ?? "StateEvents",
                Link = clickAction!
            });
        });
    }

    public void SendDebugMessage(string text, string? clickAction = null)
    {
        if(currentState.Settings.DebugEnabled)
        SendMessage(text, clickAction, "Debug");
    }

    public virtual T GetService<T>() where T : notnull
    {
        if (scope == null)
            scope = stateService.CreateAsyncScope();
        return scope.Value.ServiceProvider.GetRequiredService<T>();
    }

    public void Dispose()
    {
        scope?.Dispose();
    }
}
