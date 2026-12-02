using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class TaxonomyCodeBuilder : EntityBuilderBase<TaxonomyCode>
{
    public TaxonomyCodeBuilder(BuilderContext context) : base(context)
    {
    }

    public override TaxonomyCode BuildDefault()
    {
        return new TaxonomyCode
        {
            Code = _faker.GenerateTaxonomyCode(),
            Description = _faker.Lorem.Sentence(5)
        };
    }

    public TaxonomyCodeBuilder WithCode(string code)
    {
        LazyInit();
        _entity!.Code = code;
        return this;
    }

    public TaxonomyCodeBuilder WithDescription(string description)
    {
        LazyInit();
        _entity!.Description = description;
        return this;
    }
}