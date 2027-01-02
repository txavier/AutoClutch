using System.Security.Claims;
using AutoClutch.CQRS.Controllers;
using AutoClutch.CQRS.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AutoClutch.CQRS.Tests.Unit;

public sealed class CqrsControllerTests
{
    [Theory]
    [InlineData("test", new string[0])]
    [InlineData("test", new[] { " " })]
    [InlineData("test", new[] { "first", "second" })]
    [InlineData(null, new[] { "untrusted" })]
    public async Task Save_does_not_dispatch_without_one_authenticated_recipient(string? authenticationType, string[] identifiers)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            identifiers.Select(id => new Claim(ClaimTypes.NameIdentifier, id)), authenticationType));
        var controller = new TestController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = principal } }
        };

        // No mediator is installed: reaching dispatch on an invalid principal would fail the test.
        Assert.IsType<ForbidResult>((await controller.SaveAsync()).Result);
    }

    private sealed class TestController() : CqrsController(null!)
    {
        public Task<ActionResult<SaveReceiptDisplayView>> SaveAsync() => DispatchSaveAsync(null!, default);
    }
}
