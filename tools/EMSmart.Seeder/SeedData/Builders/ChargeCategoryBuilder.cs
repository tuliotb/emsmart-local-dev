using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class ChargeCategoryBuilder : EntityBuilderBase<ChargeCategory>
{
    public ChargeCategoryBuilder(BuilderContext context) : base(context)
    {
    }

    public override ChargeCategory BuildDefault()
    {
        return new ChargeCategory
        {
            Name = _faker.PickRandom(FakerConstants.ChargeCategories) + " " +
                   _faker.Random.Number(FakerConstants.MinUniqueNumberSuffix, FakerConstants.MaxUniqueNumberSuffix),
            IsEnabled = true
        };
    }

    public ChargeCategoryBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    public ChargeCategoryBuilder Enable() =>
        SetFlag<ChargeCategoryBuilder>(e => e.IsEnabled = true);

    public ChargeCategoryBuilder Disable() =>
        SetFlag<ChargeCategoryBuilder>(e => e.IsEnabled = false);
}