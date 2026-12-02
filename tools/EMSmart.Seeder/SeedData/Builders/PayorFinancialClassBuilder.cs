using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class PayorFinancialClassBuilder : EntityBuilderBase<PayorFinancialClass>
{
    public PayorFinancialClassBuilder(BuilderContext context) : base(context)
    {
    }

    public override PayorFinancialClass BuildDefault()
    {
        var baseName = _faker.PickRandom(FakerConstants.FinancialClasses) + " Insurance";

        return new PayorFinancialClass
        {
            Name = baseName + " " + _faker.Random.AlphaNumeric(FakerConstants.AlphanumericSuffixLength),
            IsEnabled = true,
            IntegrationId = _faker.Random.Number(FakerConstants.MinIntegrationId, FakerConstants.MaxIntegrationId)
        };
    }

    public PayorFinancialClassBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    public PayorFinancialClassBuilder Enable() =>
        SetFlag<PayorFinancialClassBuilder>(e => e.IsEnabled = true);

    public PayorFinancialClassBuilder Disable() =>
        SetFlag<PayorFinancialClassBuilder>(e => e.IsEnabled = false);
}