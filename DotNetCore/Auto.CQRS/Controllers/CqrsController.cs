using AutoClutch.CQRS.Core;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AutoClutch.CQRS.Controllers;

[Authorize]
public abstract class CqrsController(ISender sender) : ControllerBase
{
    protected ValueTask<T> DispatchAsync<T>(IQuery<T> query, CancellationToken cancellationToken) =>
        sender.Send(query, cancellationToken);

    protected async Task<ActionResult<SaveReceiptDisplayView>> DispatchSaveAsync(
        ICommand<SaveReceiptDisplayView> command, CancellationToken cancellationToken)
    {
        if (SaveRecipient.From(User) is null)
        {
            return Forbid();
        }

        try
        {
            return await sender.Send(command, cancellationToken);
        }
        catch (CqrsSaveException error)
        {
            return Problem(
                statusCode: error.Outcome == SaveOutcome.Unknown
                    ? StatusCodes.Status503ServiceUnavailable
                    : StatusCodes.Status500InternalServerError,
                title: error.Message,
                extensions: new Dictionary<string, object?> { ["operationId"] = error.OperationId });
        }
    }
}
