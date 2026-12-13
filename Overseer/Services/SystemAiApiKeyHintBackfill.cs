using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using MobileGnollHackLogger.Data;
using Overseer.Services.ApiKeyAlerts;

namespace Overseer.Services;

/// <summary>
/// Fills <see cref="SystemAiApiConfiguration.KeyHint"/> for configurations whose key was saved before
/// the column existed. Runs once at startup; the decrypted key stays in a local and is never logged.
/// </summary>
public static class SystemAiApiKeyHintBackfill
{
    /// <summary>Returns the number of configurations that got a hint.</summary>
    public static async Task<int> BackfillAsync(ApplicationDbContext db, CryptoService crypto, ILogger logger, CancellationToken ct)
    {
        var rows = await db.SystemAiApiConfigurations
            .Where(c => c.EncryptedApiKey != null && c.KeyHint == null)
            .ToListAsync(ct);

        var filled = 0;
        foreach (var row in rows)
        {
            if (string.IsNullOrEmpty(row.EncryptedApiKey)) continue;

            if (string.IsNullOrEmpty(row.ApiKeyNonce) || string.IsNullOrEmpty(row.ApiKeyTag))
            {
                LogSkipped(logger, row.Id);
                continue;
            }

            string? hint;
            try
            {
                var key = crypto.Decrypt(row.EncryptedApiKey, row.ApiKeyNonce, row.ApiKeyTag, ApiKeyAlertDispatcher.SystemApiKeyAssociatedData);
                hint = ApiKeyHint.From(key);
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
            {
                LogSkipped(logger, row.Id);
                continue;
            }

            if (hint == null) continue;

            row.KeyHint = hint;
            filled++;
        }

        if (filled > 0)
        {
            await db.SaveChangesAsync(ct);
            logger.LogInformation("API key hint backfill filled {Count} system configurations.", filled);
        }

        return filled;
    }

    private static void LogSkipped(ILogger logger, long id) =>
        logger.LogWarning("API key hint backfill skipped system configuration {Id}: the key could not be decrypted.", id);
}
