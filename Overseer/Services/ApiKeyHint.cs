namespace Overseer.Services;

/// <summary>The clear-text hint stored beside an encrypted API key: its last four characters.</summary>
public static class ApiKeyHint
{
    /// <summary>Shorter keys get no hint, so four characters are never most of the key.</summary>
    public const int MinKeyLength = 8;

    public static string? From(string? key)
    {
        var trimmed = key?.Trim();
        return trimmed != null && trimmed.Length >= MinKeyLength ? trimmed[^4..] : null;
    }
}
