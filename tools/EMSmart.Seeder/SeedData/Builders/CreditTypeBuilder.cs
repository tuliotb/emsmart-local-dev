using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class CreditTypeBuilder : EntityBuilderBase<CreditType>
{
    public CreditTypeBuilder(BuilderContext context) : base(context)
    {
    }

    public override CreditType BuildDefault()
    {
        var name = _faker.Commerce.Department() + " " + _faker.Random.AlphaNumeric(4);
        if (name.Length > 50)
        {
            name = name.Substring(0, 50);
        }

        return new CreditType
        {
            Name = name,
            IsEnabled = true,
            IntegrationId = _faker.Random.Number(FakerConstants.MinIntegrationId, FakerConstants.MaxIntegrationId)
        };
    }

    public CreditTypeBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    /// <summary>
    /// Enables this credit type.
    /// </summary>
    public CreditTypeBuilder Enable() =>
        SetFlag<CreditTypeBuilder>(e => e.IsEnabled = true);

    /// <summary>
    /// Disables this credit type.
    /// </summary>
    public CreditTypeBuilder Disable() =>
        SetFlag<CreditTypeBuilder>(e => e.IsEnabled = false);
}