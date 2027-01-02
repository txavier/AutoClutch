namespace AutoClutch.AutoError;

/// <summary>
/// Collects errors raised while configuring or evaluating rules, so callers inspect the error list
/// instead of catching exceptions. Modelled on Fingerprint's <c>IErrorService</c>.
/// </summary>
/// <remarks>
/// Pass a shared, request-scoped instance when an engine or service is registered as a singleton,
/// because errors written to an instance-owned service otherwise accumulate across requests.
/// </remarks>
public interface IErrorService
{
    /// <summary>Whether any error has been recorded.</summary>
    bool HasErrors { get; }

    /// <summary>Records an error message. Null or whitespace messages are ignored.</summary>
    void AddError(string errorMessage);

    /// <summary>Records each of <paramref name="errorMessages"/>. A null sequence is ignored.</summary>
    void AddErrors(IEnumerable<string> errorMessages);

    /// <summary>Every recorded error, in the order it was added.</summary>
    IEnumerable<string> GetErrorList();

    /// <summary>All recorded errors joined into one message, or a placeholder when none exist.</summary>
    string GetAggregateErrorMessage();

    /// <summary>Discards every recorded error, for reuse of a shared service between requests.</summary>
    void Clear();
}

/// <summary>Default in-memory <see cref="IErrorService"/>.</summary>
public class ErrorService : IErrorService
{
    private readonly List<string> _errorList = [];

    public bool HasErrors => _errorList.Count > 0;

    public void AddError(string errorMessage)
    {
        if (!string.IsNullOrWhiteSpace(errorMessage))
        {
            _errorList.Add(errorMessage);
        }
    }

    public void AddErrors(IEnumerable<string> errorMessages)
    {
        if (errorMessages is null)
        {
            return;
        }

        foreach (var errorMessage in errorMessages)
        {
            AddError(errorMessage);
        }
    }

    public IEnumerable<string> GetErrorList() => _errorList.ToArray();

    public string GetAggregateErrorMessage() => GetAggregateErrorMessage(_errorList);

    public void Clear() => _errorList.Clear();

    /// <summary>
    /// Joins distinct non-blank messages with spaces, or returns a placeholder when the list has no
    /// usable message.
    /// </summary>
    public static string GetAggregateErrorMessage(IEnumerable<string> errorList)
    {
        if (errorList is null)
        {
            return "No specific error information available.";
        }

        var distinct = errorList
            .Where(message => !string.IsNullOrWhiteSpace(message))
            .Distinct()
            .ToList();

        if (distinct.Count == 0)
        {
            return "No specific error information available.";
        }

        return distinct.Aggregate((initial, next) => $"{initial} {next}");
    }
}
