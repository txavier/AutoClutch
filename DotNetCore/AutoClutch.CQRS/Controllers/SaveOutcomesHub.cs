using AutoClutch.CQRS.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;

namespace AutoClutch.CQRS.Controllers;

public interface ISaveOutcomeClient
{
    Task SaveCompleted(SaveOutcomeDisplayView outcome);
}

[Authorize]
public sealed class SaveOutcomesHub : Hub<ISaveOutcomeClient>
{
    public override async Task OnConnectedAsync()
    {
        var recipient = SaveRecipient.From(Context.User);
        if (recipient is null)
        {
            Context.Abort();
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, SaveRecipient.Group(recipient), Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }
}

public static class CqrsEndpointExtensions
{
    public static HubEndpointConventionBuilder MapSaveOutcomesHub(this IEndpointRouteBuilder endpoints, string pattern) =>
        endpoints.MapHub<SaveOutcomesHub>(pattern, options => options.CloseOnAuthenticationExpiration = true);
}
