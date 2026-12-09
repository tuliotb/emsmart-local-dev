using EMSmart.Seeder.Specs;
using EMSmartApi.Domain.Entities;
using EMSmart.Seeder.Model;
using Microsoft.EntityFrameworkCore;

namespace EMSmart.Seeder.Reporting;

public sealed record SeededEntities(int? ProviderId, int? PayorId, int? PatientId, IReadOnlyList<SeededEncounter> Encounters,
    IReadOnlyDictionary<string, IReadOnlyList<int>>? CreatedIds = null);

public sealed record SeededEncounter(int Id, string? EncounterNumber, string? Status,
    int? ProviderId, int? PatientId, int? PrimaryPayorId, string? LevelOfService,
    int NotesCount, int TagsCount, bool Reused, string ApiUrl, string? UiUrl, SeededEncounterUrls? Urls = null,
    string? Key = null, string? LegacyAccountId = null);

public sealed record SeededEncounterUrls(string Info, string Billing, string Financial, string Charges, string Notes,
    string? Provider, string? Payor, string? Encounter = null);

internal sealed class SeedRunDetails(DbContext db) : IDisposable
{
    private readonly HashSet<object> _inserted = new(ReferenceEqualityComparer.Instance);
    private object[] _pending = [];

    public Dictionary<string, int> Created => _inserted.GroupBy(row => row.GetType().Name)
        .ToDictionary(group => group.Key, group => group.Count());

    public void Start()
    {
        db.SavingChanges += OnSaving;
        db.SavedChanges += OnSaved;
    }

    private void OnSaving(object? sender, SavingChangesEventArgs args)
    {
        var autoDetectChanges = db.ChangeTracker.AutoDetectChangesEnabled;
        if (autoDetectChanges)
        {
            db.ChangeTracker.DetectChanges();
        }
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            _pending = db.ChangeTracker.Entries().Where(entry => entry.State == EntityState.Added)
                .Select(entry => entry.Entity).ToArray();
        }
        finally
        {
            db.ChangeTracker.AutoDetectChangesEnabled = autoDetectChanges;
        }
    }

    private void OnSaved(object? sender, SavedChangesEventArgs args) => _inserted.UnionWith(_pending);

    public async Task<SeededEntities> GetEntitiesAsync(SeedContext context, IReadOnlyDictionary<string, object>? links, CancellationToken ct)
    {
        var encounters = context.GetCreated<Encounter>().Concat(_inserted.OfType<Encounter>())
            .DistinctBy(encounter => encounter.Id).Where(encounter => encounter.Id > 0).ToArray();
        var ids = encounters.Select(encounter => encounter.Id).ToArray();
        var notes = new Dictionary<int, int>();
        var tags = new Dictionary<int, int>();
        var levels = new Dictionary<int, string?>();
        if (ids.Length > 0)
        {
            notes = await context.Db.EncounterNotes.Where(row => ids.Contains(row.EncounterId))
                .GroupBy(row => row.EncounterId).Select(group => new { Id = group.Key, Count = group.Count() })
                .ToDictionaryAsync(row => row.Id, row => row.Count, ct);
            if (db.Model.FindEntityType(typeof(EncounterTag)) is not null)
            {
                tags = await db.Set<EncounterTag>().Where(row => ids.Contains(row.EncounterId) && row.Key != SpecValidator.BadDebtBalanceTag)
                    .GroupBy(row => row.EncounterId).Select(group => new { Id = group.Key, Count = group.Count() })
                    .ToDictionaryAsync(row => row.Id, row => row.Count, ct);
            }
            var levelIds = encounters.Where(row => row.LevelOfServiceId.HasValue)
                .Select(row => row.LevelOfServiceId!.Value).Distinct().ToArray();
            levels = await context.Db.LevelsOfService.Where(row => levelIds.Contains(row.Id))
                .ToDictionaryAsync(row => row.Id, row => row.Name, ct);
        }

        var encounterKeys = new Dictionary<int, string>();
        if (links is not null)
        {
            foreach (var (key, value) in links)
            {
                if (value is Encounter enc && enc.Id > 0 && !string.Equals(key, "encounter", StringComparison.OrdinalIgnoreCase))
                {
                    encounterKeys.TryAdd(enc.Id, key);
                }
            }
        }

        var apiBase = Environment.GetEnvironmentVariable("EMSEEDER_API_URL")?.TrimEnd('/') ?? "http://127.0.0.1:5001";
        var uiBase = Environment.GetEnvironmentVariable("EMSEEDER_UI_URL")?.TrimEnd('/') ?? "http://127.0.0.1:4200";
        var details = encounters.Select(row =>
        {
            var encounterUrl = $"{apiBase}/v1/encounters/{row.Id}";
            var urls = new SeededEncounterUrls($"{encounterUrl}/info", $"{encounterUrl}/billing", $"{encounterUrl}/financial",
                $"{apiBase}/v1/encounters/charge-transactions?encounterId={row.Id}",
                $"{apiBase}/v1/encounter-note?EncounterId={row.Id}",
                row.ProviderId is int providerId ? $"{apiBase}/v1/providers/{providerId}" : null,
                row.PrimaryPayorId is int payorId ? $"{apiBase}/v1/payors/{payorId}" : null,
                encounterUrl);
            return new SeededEncounter(row.Id, row.EncounterNumber, row.Status?.ToString(),
                row.ProviderId, row.PatientId, row.PrimaryPayorId,
                row.LevelOfServiceId is int levelId ? levels.GetValueOrDefault(levelId) : null,
                notes.GetValueOrDefault(row.Id), tags.GetValueOrDefault(row.Id), !_inserted.Contains(row), urls.Info,
                row.PatientId is int patientId ? $"{uiBase}/rcm-processing/patient/{patientId}?encounterId={row.Id}" : null, urls,
                encounterKeys.GetValueOrDefault(row.Id), row.LegacyAccountId);
        }).ToArray();
        var first = details.FirstOrDefault();
        var createdIds = new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal);
        foreach (var group in _inserted.GroupBy(row => row.GetType().Name))
        {
            var groupIds = group
                .Select(ExtractIntId)
                .Where(id => id is > 0)
                .Select(id => id!.Value)
                .Distinct()
                .Order()
                .ToArray();
            if (groupIds.Length > 0)
            {
                createdIds[group.Key] = groupIds;
            }
        }
        var linkedProviderId = links?.GetValueOrDefault("provider") is Provider linkedProvider && linkedProvider.Id > 0 ? linkedProvider.Id : (int?)null;
        var linkedPayorId = links?.GetValueOrDefault("payor") is Payor linkedPayor && linkedPayor.Id > 0 ? linkedPayor.Id : (int?)null;
        var linkedPatientId = links?.GetValueOrDefault("patient") is Patient linkedPatient && linkedPatient.Id > 0 ? linkedPatient.Id : (int?)null;
        return new SeededEntities(
            first?.ProviderId ?? linkedProviderId ?? _inserted.OfType<Provider>().FirstOrDefault()?.Id,
            first?.PrimaryPayorId ?? linkedPayorId ?? _inserted.OfType<Payor>().FirstOrDefault()?.Id,
            first?.PatientId ?? linkedPatientId ?? _inserted.OfType<Patient>().FirstOrDefault()?.Id, details,
            createdIds.Count > 0 ? createdIds : null);
    }

    private static int? ExtractIntId(object entity)
    {
        var prop = entity.GetType().GetProperty("Id");
        return prop?.PropertyType == typeof(int) && prop.GetValue(entity) is int id ? id : null;
    }

    public void Dispose()
    {
        db.SavingChanges -= OnSaving;
        db.SavedChanges -= OnSaved;
    }
}
