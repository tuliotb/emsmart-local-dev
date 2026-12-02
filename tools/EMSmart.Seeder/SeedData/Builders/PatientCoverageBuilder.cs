using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class PatientCoverageBuilder : EntityBuilderBase<PatientCoverage>
{
    public PatientCoverageBuilder(BuilderContext context) : base(context)
    {
    }

    public override PatientCoverage BuildDefault()
    {
        // Note: Foreign keys are inferred by EF Core from navigation properties
        return new PatientCoverage
        {
            CoverageType = _faker.Random.Enum<CoverageType>(),
            Order = 1,
            PolicyNumber = _faker.Random.Replace("####-####-####"),
            GroupNumber = _faker.Random.Replace("GRP-#####"),
            EffectiveOnDate = _faker.Date.Past(FakerConstants.PastYearsForDates).SetKindUnspecified(),
            EffectiveUntilDate = _faker.Date.Future(FakerConstants.FutureYearsForDates).SetKindUnspecified(),
            FirstName = _faker.Name.FirstName(),
            LastName = _faker.Name.LastName(),
            PatientRelationToSubscriber = _faker.PickRandom<PatientRelationToSubscriber>(),
            Gender = _faker.Random.Enum<Gender>(),
            BirthDate = _faker.Date.Past(FakerConstants.PastYearsRange * FakerConstants.PastYearsForDates).SetKindUnspecified(),
            IsAssignmentAccepted = true
        };
    }

    public PatientCoverageBuilder WithPatient(Patient patient)
    {
        LazyInit();
        _entity!.Patient = patient;
        return this;
    }

    public PatientCoverageBuilder WithPayor(Payor payor)
    {
        LazyInit();
        _entity!.Payor = payor;
        return this;
    }

    public PatientCoverageBuilder WithOrder(int order)
    {
        LazyInit();
        _entity!.Order = order;
        return this;
    }

    public PatientCoverageBuilder WithEffectiveDates(DateTime? effectiveOn, DateTime? effectiveUntil)
    {
        LazyInit();
        if (effectiveOn.HasValue)
        {
            _entity!.EffectiveOnDate = effectiveOn.Value.SetKindUnspecified();
        }

        if (effectiveUntil.HasValue)
        {
            _entity!.EffectiveUntilDate = effectiveUntil.Value.SetKindUnspecified();
        }

        return this;
    }

    public PatientCoverageBuilder WithPayorName(string payorName)
    {
        LazyInit();
        _entity!.PayorName = payorName;
        return this;
    }

    public override async Task<PatientCoverage> Build()
    {
        LazyInit();

        // Auto-select a payor if not set
        if (_entity!.Payor == null)
        {
            var payor = _context.GetRandom<Payor>();
            if (payor == null)
            {
                throw new InvalidOperationException(NoEntitiesFoundMessage<Payor>());
            }

            _entity!.Payor = payor;
        }

        return await base.Build();
    }
}