using System.Text.Json;

namespace EMSmart.Seeder.Specs;

public sealed record SeedSpec
{
    public required string Key { get; init; }
    public ProviderSpec? Provider { get; init; }
    public PayorSpec? Payor { get; init; }
    public PatientSpec? Patient { get; init; }
    public IReadOnlyList<EncounterSpec> Encounters { get; init; } = [];
    public IReadOnlyList<EntitySpec> Entities { get; init; } = [];
}

public sealed record ProviderSpec(string? Name = null, string? State = null, string? Npi = null, string? Ein = null, string? Alias = null);
public sealed record PayorSpec(string? Name = null, string? Alias = null, string? State = null);
public sealed record PatientSpec(string? FirstName = null, string? LastName = null, DateOnly? DateOfBirth = null,
    int? Age = null, string? Gender = null, string? State = null, string? Ssn = null);

public sealed record EncounterSpec
{
    public string? Key { get; init; }
    public string? LevelOfService { get; init; }
    public string? Status { get; init; }
    public string? ResponseType { get; init; }
    public string? Track { get; init; }
    public string? Step { get; init; }
    public DateOnly? DateOfService { get; init; }
    public string? EncounterNumber { get; init; }
    public decimal? Mileage { get; init; }
    public string? ChiefComplaint { get; init; }
    public ProviderSpec? Provider { get; init; }
    public PayorSpec? Payor { get; init; }
    public PatientSpec? Patient { get; init; }
    public IReadOnlyList<NoteSpec> Notes { get; init; } = [];
    public IReadOnlyList<string> Diagnoses { get; init; } = [];
    public IReadOnlyList<ChargeSpec> Charges { get; init; } = [];
    public IReadOnlyList<string> Tags { get; init; } = [];
    public Dictionary<string, JsonElement>? Properties { get; init; }
}

public sealed record NoteSpec
{
    public required string Body { get; init; }
    public string? Category { get; init; }
    public bool IsPinned { get; init; }
}

public sealed record ChargeSpec
{
    public required string Hcpcs { get; init; }
    public decimal? Quantity { get; init; }
    public decimal? UnitPrice { get; init; }
    public string? Status { get; init; }
}

public sealed record EntitySpec
{
    public required string Type { get; init; }
    public string? Key { get; init; }
    public JsonElement LinkTo { get; init; }
    public Dictionary<string, JsonElement>? Values { get; init; }
}
