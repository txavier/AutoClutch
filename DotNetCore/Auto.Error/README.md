# AutoClutch.AutoError

AutoClutch.AutoError holds the shared error collection used by AutoClutch libraries: `IErrorService`
and its default in-memory implementation `ErrorService`. Services and rule engines record problems
there so callers inspect an error list instead of catching exceptions. The shape follows
Fingerprint's error service (`AddError`, `AddErrors`, `GetErrorList`, `GetAggregateErrorMessage`),
with `HasErrors` and `Clear` added for convenience.

## Usage

```csharp
public sealed class ContractService
{
    private readonly IErrorService _errorService;

    public ContractService(IErrorService errorService)
    {
        _errorService = errorService;
    }

    public contract? Close(contract entity)
    {
        if (entity.payments.Any(payment => !payment.paymentOut.HasValue))
        {
            _errorService.AddError("A closing contract needs a payment-out date on every payment.");
            return null;
        }

        return entity;
    }
}
```

Register one instance per request when the consumer is scoped or singleton-shared:

```csharp
services.AddScoped<IErrorService, ErrorService>();
```

Callers check `errorService.HasErrors`, enumerate `GetErrorList()`, or call
`GetAggregateErrorMessage()` (distinct non-blank messages joined with spaces, or
`"No specific error information available."` when empty). `ErrorService.GetAggregateErrorMessage(IEnumerable<string>)`
is a static overload for formatting an existing list.

## Boundaries

`ErrorService` is an in-memory list, not thread-safe and not persisted; choose the lifetime that
matches how long the error list should live. `AutoClutch.AutoError` targets .NET 10 only.
