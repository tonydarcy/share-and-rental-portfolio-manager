using PortfolioManager.Core.Payouts;

namespace PortfolioManager.Core.Accounting;

/// <summary>Turns a bank line matched by a property rule into the rental entry it records.</summary>
public static class RentalRule
{
    /// <summary>The rental amount named by its column, its short key (e.g. InterestOnLoans) or its label; null if none.</summary>
    public static RentalField? Field(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        name = name.Trim();
        return RentalPayoutInput.Fields.FirstOrDefault(f =>
            string.Equals(f.Column, name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(RentalPayoutInput.Key(f), name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(f.Label, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The rental entry for the whole line, or why it can't be made (a withdrawal can't be rent, a deposit can't be an expense).
    /// </summary>
    public static (RentalPayoutInput? Input, string? Error) Entry(AllocationRule rule, UnallocatedLine line)
    {
        if (Field(rule.RentalField) is not { } field || string.IsNullOrWhiteSpace(rule.PropertyCode))
            return (null, "The rule has no property or rental amount.");
        if (field.IsIncome != line.IsDeposit)
            return (null, field.IsIncome ? $"{field.Label} must be a deposit." : $"{field.Label} must be a withdrawal.");
        var input = new RentalPayoutInput
        {
            PropertyCode = rule.PropertyCode.Trim(),
            ExchangeCode = "PROP",
            Date = line.Date.ToDateTime(TimeOnly.MinValue),
            Comment = (rule.Description ?? line.Description) is { } c && c.Length > 500 ? c[..500] : rule.Description ?? line.Description,
        };
        input.Amounts[RentalPayoutInput.Fields.ToList().IndexOf(field)] = Math.Abs(line.Amount);
        return (input, null);
    }
}
