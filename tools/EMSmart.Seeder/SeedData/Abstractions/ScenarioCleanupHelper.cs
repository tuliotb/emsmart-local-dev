using EMSmart.Seeder.Model;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using Microsoft.EntityFrameworkCore;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;

public static class ScenarioCleanupHelper
{
    public static async Task CleanupEncountersBySeedIdentityPrefixAsync(
        BuilderContext builderContext,
        string seedIdentityPrefix,
        CancellationToken cancellationToken = default,
        bool includeNative = false,
        string? identitySeparator = null)
    {
        if (string.IsNullOrWhiteSpace(seedIdentityPrefix) ||
            (includeNative && (!seedIdentityPrefix.StartsWith("SEED-", StringComparison.Ordinal) || seedIdentityPrefix.Length <= 5)))
        {
            throw new ArgumentException("Cleanup requires a scenario-specific seed prefix.", nameof(seedIdentityPrefix));
        }

        var db = builderContext.DbContext;
        var prefix = seedIdentityPrefix + identitySeparator;
        var targetEncounters = await db.Encounters
            .Where(e => (e.LegacySystem == EncounterNumberGenerator.SeedLegacySystem || (includeNative && e.LegacySystem == null))
                && e.LegacyAccountId != null
                && (e.LegacyAccountId == seedIdentityPrefix || e.LegacyAccountId.StartsWith(prefix)))
            .Select(e => new { e.Id, e.PatientId })
            .ToListAsync(cancellationToken);

        await new ModelAwareCleanup((DbContext)db).CleanupAsync(
            targetEncounters.Select(e => e.Id).ToArray(),
            targetEncounters.Where(e => e.PatientId.HasValue).Select(e => e.PatientId!.Value).Distinct().ToArray(),
            cancellationToken);
    }
}
