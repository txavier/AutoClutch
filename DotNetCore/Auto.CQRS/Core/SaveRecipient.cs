using System.Security.Claims;

namespace AutoClutch.CQRS.Core;

internal static class SaveRecipient
{
    internal static string? From(ClaimsPrincipal? principal)
    {
        var ids = principal?.Identities
            .Where(identity => identity.IsAuthenticated)
            .SelectMany(identity => identity.FindAll(ClaimTypes.NameIdentifier))
            .Select(claim => claim.Value)
            .Distinct(StringComparer.Ordinal)
            .Take(2)
            .ToArray();
        return ids is [var id] && !string.IsNullOrWhiteSpace(id) ? id : null;
    }

    internal static string Group(string recipient) => $"AutoClutch.CQRS:{recipient}";
}
