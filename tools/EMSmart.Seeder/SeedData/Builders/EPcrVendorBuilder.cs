using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class EPcrVendorBuilder : EntityBuilderBase<EPcrVendor>
{
    public EPcrVendorBuilder(BuilderContext context) : base(context)
    {
    }

    public override EPcrVendor BuildDefault()
    {
        return new EPcrVendor
        {
            Name = _faker.PickRandom(FakerConstants.EPcrVendors) + " " +
                   _faker.Random.Number(FakerConstants.MinUniqueNumberSuffix, FakerConstants.MaxUniqueNumberSuffix),
            IsEnabled = true
        };
    }

    public EPcrVendorBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    public EPcrVendorBuilder Enable() =>
        SetFlag<EPcrVendorBuilder>(e => e.IsEnabled = true);

    public EPcrVendorBuilder Disable() =>
        SetFlag<EPcrVendorBuilder>(e => e.IsEnabled = false);
}