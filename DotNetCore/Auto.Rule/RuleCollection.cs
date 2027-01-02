namespace AutoClutch.AutoRule;

/// <summary>Shared rule-list validation for engines: invalid entries are recorded, never thrown.</summary>
internal static class RuleCollection
{
    internal static IReadOnlyList<TRule> Accept<TRule>(
        IEnumerable<TRule>? rules,
        IErrorService errorService,
        string ownerName)
        where TRule : class
    {
        var accepted = new List<TRule>();
        if (rules is null)
        {
            errorService.AddError($"{ownerName} was given a null rule collection.");
            return accepted;
        }

        foreach (var rule in rules)
        {
            if (rule is null)
            {
                errorService.AddError($"{ownerName} ignored a null rule entry.");
                continue;
            }

            accepted.Add(rule);
        }

        return accepted;
    }
}
