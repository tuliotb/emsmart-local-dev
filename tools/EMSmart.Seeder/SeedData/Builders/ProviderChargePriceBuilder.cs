using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class ProviderChargePriceBuilder : EntityBuilderBase<ProviderChargePrice>
{
    public ProviderChargePriceBuilder(BuilderContext context) : base(context)
    {
    }

    public override ProviderChargePrice BuildDefault()
    {
        var setting = _context.GetRandom<ProviderChargeSetting>();
        var today = DateTime.UtcNow.Date.SetKindUnspecified();

        return new ProviderChargePrice
        {
            ProviderChargeSetting = setting,
            ProviderChargeSettingId = setting?.Id ?? 0,
            Price = _faker.Random.Number(500, 20000),
            EffectiveOnDate = today.AddDays(-1),
            EffectiveUntilDate = today.AddYears(1)
        };
    }

    public ProviderChargePriceBuilder WithProviderChargeSetting(ProviderChargeSetting setting)
    {
        LazyInit();
        _entity!.ProviderChargeSetting = setting;
        _entity!.ProviderChargeSettingId = setting.Id;
        return this;
    }

    public ProviderChargePriceBuilder WithPrice(int priceCents)
    {
        LazyInit();
        _entity!.Price = priceCents;
        return this;
    }

    public ProviderChargePriceBuilder WithEffectiveDates(DateTime effectiveOn, DateTime effectiveUntil)
    {
        LazyInit();
        _entity!.EffectiveOnDate = effectiveOn.SetKindUnspecified();
        _entity!.EffectiveUntilDate = effectiveUntil.SetKindUnspecified();
        return this;
    }

    public override async Task<ProviderChargePrice> Build()
    {
        LazyInit();

        if (_entity!.ProviderChargeSetting == null && _entity.ProviderChargeSettingId == 0)
        {
            var setting = _context.GetRandom<ProviderChargeSetting>()
                ?? throw new InvalidOperationException(NoEntitiesFoundMessage<ProviderChargeSetting>());
            _entity.ProviderChargeSetting = setting;
        }

        return await base.Build();
    }
}