using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class HcpcsCodeBuilder : EntityBuilderBase<HcpcsCode>
{
    public HcpcsCodeBuilder(BuilderContext context) : base(context)
    {
    }

    public override HcpcsCode BuildDefault()
    {
        return new HcpcsCode
        {
            Code = _faker.GenerateHcpcsCode(),
            Description = _faker.Lorem.Sentence(5)
        };
    }

    public HcpcsCodeBuilder WithCode(string code)
    {
        LazyInit();
        _entity!.Code = code;
        return this;
    }

    public HcpcsCodeBuilder WithDescription(string description)
    {
        LazyInit();
        _entity!.Description = description;
        return this;
    }
}