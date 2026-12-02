using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class ParentPayorOrganizationBuilder : EntityBuilderBase<ParentPayorOrganization>
{
    public ParentPayorOrganizationBuilder(BuilderContext context) : base(context)
    {
    }

    public override ParentPayorOrganization BuildDefault()
    {
        return new ParentPayorOrganization
        {
            Name = _faker.Company.CompanyName() + " Insurance Group " +
                   _faker.Random.Number(FakerConstants.MinUniqueNumberSuffix, FakerConstants.MaxUniqueNumberSuffix)
        };
    }

    public ParentPayorOrganizationBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }
}