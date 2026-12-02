using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class ProviderChargeSettingBuilder : EntityBuilderBase<ProviderChargeSetting>
{
    public ProviderChargeSettingBuilder(BuilderContext context) : base(context)
    {
    }

    public override ProviderChargeSetting BuildDefault()
    {
        var charge = _context.GetRandom<Charge>();
        var provider = _context.GetRandom<Provider>();

        return new ProviderChargeSetting
        {
            Charge = charge,
            ChargeId = charge?.Id ?? 0,
            Provider = provider,
            ProviderId = provider?.Id ?? 0,
            IsEnabled = true,
            IsQuantityRestricted = false,
            MinimumQuantity = null,
            MaximumQuantity = null,
            TaxonomyId = _context.GetRandom<TaxonomyCode>()?.Id
        };
    }

    public ProviderChargeSettingBuilder WithCharge(Charge charge)
    {
        LazyInit();
        _entity!.Charge = charge;
        _entity!.ChargeId = charge.Id;
        return this;
    }

    public ProviderChargeSettingBuilder WithProvider(Provider provider)
    {
        LazyInit();
        _entity!.Provider = provider;
        _entity!.ProviderId = provider.Id;
        return this;
    }

    public ProviderChargeSettingBuilder WithQuantityRange(decimal minimum, decimal maximum)
    {
        LazyInit();
        _entity!.IsQuantityRestricted = true;
        _entity!.MinimumQuantity = minimum;
        _entity!.MaximumQuantity = maximum;
        return this;
    }

    public ProviderChargeSettingBuilder Enable() =>
        SetFlag<ProviderChargeSettingBuilder>(e => e.IsEnabled = true);

    public ProviderChargeSettingBuilder Disable() =>
        SetFlag<ProviderChargeSettingBuilder>(e => e.IsEnabled = false);

    public override async Task<ProviderChargeSetting> Build()
    {
        LazyInit();

        if (_entity!.Charge == null && _entity.ChargeId == 0)
        {
            var charge = _context.GetRandom<Charge>()
                ?? throw new InvalidOperationException(NoEntitiesFoundMessage<Charge>());
            _entity.Charge = charge;
        }

        if (_entity!.Provider == null && _entity.ProviderId == 0)
        {
            var provider = _context.GetRandom<Provider>()
                ?? throw new InvalidOperationException(NoEntitiesFoundMessage<Provider>());
            _entity.Provider = provider;
        }

        return await base.Build();
    }
}