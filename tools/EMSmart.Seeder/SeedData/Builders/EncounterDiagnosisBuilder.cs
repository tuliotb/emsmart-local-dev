using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class EncounterDiagnosisBuilder : EntityBuilderBase<EncounterDiagnosis>
{
    public EncounterDiagnosisBuilder(BuilderContext context) : base(context)
    {
    }

    public override EncounterDiagnosis BuildDefault()
    {
        // Note: Foreign keys are inferred by EF Core from navigation properties
        // No need to set EncounterId or DiagnosisId explicitly
        return new EncounterDiagnosis
        {
            Order = 1
        };
    }

    public EncounterDiagnosisBuilder WithEncounter(Encounter encounter)
    {
        LazyInit();
        _entity!.Encounter = encounter;
        _entity!.EncounterId = encounter.Id;
        return this;
    }

    /// <summary>
    /// Sets the encounter by ID.
    /// </summary>
    public EncounterDiagnosisBuilder WithEncounterId(int encounterId)
    {
        LazyInit();
        _entity!.EncounterId = encounterId;
        return this;
    }

    public EncounterDiagnosisBuilder WithDiagnosis(Diagnosis diagnosis)
    {
        LazyInit();
        _entity!.Diagnosis = diagnosis;
        _entity!.DiagnosisId = diagnosis.Id;
        return this;
    }

    /// <summary>
    /// Sets the diagnosis by ID.
    /// </summary>
    public EncounterDiagnosisBuilder WithDiagnosisId(int diagnosisId)
    {
        LazyInit();
        _entity!.DiagnosisId = diagnosisId;
        return this;
    }

    public EncounterDiagnosisBuilder WithOrder(int order)
    {
        LazyInit();
        _entity!.Order = order;
        return this;
    }

    public override async Task<EncounterDiagnosis> Build()
    {
        LazyInit();

        // Validate required FK - EncounterId is required per EF config
        if (_entity!.Encounter == null && _entity.EncounterId == 0)
        {
            throw new InvalidOperationException(
                "Encounter must be set on EncounterDiagnosis. Use WithEncounter() or WithEncounterId().");
        }

        // Auto-select a diagnosis if not set
        if (_entity!.Diagnosis == null && _entity.DiagnosisId == 0)
        {
            var diagnosis = _context.GetRandom<Diagnosis>();
            if (diagnosis == null)
            {
                throw new InvalidOperationException(NoEntitiesFoundMessage<Diagnosis>());
            }

            _entity!.Diagnosis = diagnosis;
        }

        return await base.Build();
    }
}