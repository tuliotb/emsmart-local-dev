using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class CollectionAgencyBuilder : EntityBuilderBase<CollectionAgency>
{
    public CollectionAgencyBuilder(BuilderContext context) : base(context)
    {
    }

    public override CollectionAgency BuildDefault()
    {
        return new CollectionAgency
        {
            Name = _faker.Company.CompanyName() + " Collections",
            IsEnabled = true
        };
    }

    public CollectionAgencyBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    public CollectionAgencyBuilder Enable()
    {
        return SetFlag<CollectionAgencyBuilder>(e => e.IsEnabled = true);
    }

    public CollectionAgencyBuilder Disable()
    {
        return SetFlag<CollectionAgencyBuilder>(e => e.IsEnabled = false);
    }
}