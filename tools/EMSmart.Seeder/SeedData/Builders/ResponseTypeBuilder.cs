using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class ResponseTypeBuilder : EntityBuilderBase<ResponseType>
{
    public ResponseTypeBuilder(BuilderContext context) : base(context)
    {
    }

    public override ResponseType BuildDefault()
    {
        return new ResponseType
        {
            Name = _faker.Commerce.Department() + " Response " +
                   _faker.Random.Number(FakerConstants.MinUniqueNumberSuffix, FakerConstants.MaxUniqueNumberSuffix),
            Category = _faker.Random.Enum<ResponseTypeCategory>(),
            IsEnabled = true
        };
    }

    public ResponseTypeBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    public ResponseTypeBuilder WithCategory(ResponseTypeCategory category)
    {
        LazyInit();
        _entity!.Category = category;
        return this;
    }

    public ResponseTypeBuilder Enable() =>
        SetFlag<ResponseTypeBuilder>(e => e.IsEnabled = true);

    public ResponseTypeBuilder Disable() =>
        SetFlag<ResponseTypeBuilder>(e => e.IsEnabled = false);
}