namespace AutoTest.Desktop.Projects;

/// <summary>
/// Identify a production project from the model and customer already owned by
/// that ECU project. The full physical barcode remains the DUT identity.
/// No fixed number of fields, date format or serial length is invented here.
/// </summary>
public static class StationBarcodeMatcher
{
    public static bool ValidRaw(string? raw) =>
        !string.IsNullOrEmpty(raw) && raw.Length <= 256 &&
        string.Equals(raw, raw.Trim(), StringComparison.Ordinal) &&
        raw.All(character => character is >= '!' and <= '~');

    public static bool Matches(string raw, string model, string customer)
    {
        if (!ValidRaw(raw) || string.IsNullOrWhiteSpace(model) ||
            string.IsNullOrWhiteSpace(customer)) return false;

        // The most common labels begin with model + delimiter + customer.
        // Infer the delimiter from the label; it is not forced to '-'.
        if (raw.StartsWith(model, StringComparison.OrdinalIgnoreCase) &&
            raw.Length > model.Length + 1)
        {
            var delimiter = raw[model.Length];
            if (!char.IsLetterOrDigit(delimiter) && delimiter is >= '!' and <= '~')
            {
                var remainder = raw.AsSpan(model.Length + 1);
                if (remainder.StartsWith(customer, StringComparison.OrdinalIgnoreCase))
                {
                    var afterCustomer = model.Length + 1 + customer.Length;
                    if (raw.Length > afterCustomer + 1 &&
                        raw[afterCustomer] == delimiter)
                        return true;
                }
            }
        }

        // Fixed-width labels can omit delimiters. The full suffix is still
        // required to distinguish the physical ECU from its model/customer.
        var combined = model + customer;
        return raw.Length > combined.Length &&
            raw.StartsWith(combined, StringComparison.OrdinalIgnoreCase);
    }
}
