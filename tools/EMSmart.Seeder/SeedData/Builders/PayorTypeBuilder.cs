using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class PayorTypeBuilder : EntityBuilderBase<PayorType>
{
    public PayorTypeBuilder(BuilderContext context) : base(context)
    {
    }

    public override PayorType BuildDefault()
    {
        return new PayorType
        {
            Name = _faker.PickRandom(FakerConstants.PayorTypes) + " " +
                   _faker.Random.Number(FakerConstants.MinUniqueNumberSuffix, FakerConstants.MaxUniqueNumberSuffix),
            PaymentSourceCode = _faker.Random.String2(FakerConstants.PaymentSourceCodeLength, FakerConstants.AlphanumericCharacters),
            IsEnabled = true
        };
    }

    public PayorTypeBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    public PayorTypeBuilder Enable() =>
        SetFlag<PayorTypeBuilder>(e => e.IsEnabled = true);

    public PayorTypeBuilder Disable() =>
        SetFlag<PayorTypeBuilder>(e => e.IsEnabled = false);
}