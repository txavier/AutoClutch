using Microsoft.Extensions.Logging;

namespace AutoClutch.Log.Core;

public sealed partial class AuditLogger(ILogger<AuditLogger> logger)
{
    public void Record(string action, string entityKey, string? actor = null) =>
        LogAuditEvent(logger, action, entityKey, actor);

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Audit: {Action} on {EntityKey} by {Actor}")]
    private static partial void LogAuditEvent(ILogger logger, string action, string entityKey, string? actor);
}
