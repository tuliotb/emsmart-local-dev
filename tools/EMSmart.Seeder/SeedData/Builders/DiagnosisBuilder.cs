using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class DiagnosisBuilder : EntityBuilderBase<Diagnosis>
{
    public DiagnosisBuilder(BuilderContext context) : base(context)
    {
    }

    public override Diagnosis BuildDefault()
    {
        return new Diagnosis
        {
            Icd10Code = _faker.PickRandom(FakerConstants.CommonIcd10Codes),
            Description = _faker.Lorem.Sentence(8),
            EffectiveOnDate = _faker.Date.Past(FakerConstants.PastYearsForDates).SetKindUnspecified(),
            EffectiveUntilDate = _faker.Date.Future(FakerConstants.FutureYearsForDates).SetKindUnspecified(),
            PolicyDescription = _faker.Lorem.Paragraph()
        };
    }

    public DiagnosisBuilder WithIcd10Code(string icd10Code)
    {
        LazyInit();
        _entity!.Icd10Code = icd10Code;
        return this;
    }

    public DiagnosisBuilder WithDescription(string description)
    {
        LazyInit();
        _entity!.Description = description;
        return this;
    }
}