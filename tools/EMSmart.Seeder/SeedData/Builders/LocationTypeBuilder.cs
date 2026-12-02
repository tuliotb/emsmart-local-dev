using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class LocationTypeBuilder : EntityBuilderBase<LocationType>
{
    public LocationTypeBuilder(BuilderContext context) : base(context)
    {
    }

    public override LocationType BuildDefault()
    {
        var baseName = _faker.PickRandom(FakerConstants.LocationTypes);

        return new LocationType
        {
            Name = baseName + " " + _faker.Random.AlphaNumeric(FakerConstants.AlphanumericSuffixLength),
            DefaultModifier = _faker.Random.String2(2, FakerConstants.UppercaseLetters),
            IsEnabled = true
        };
    }

    public LocationTypeBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }
}