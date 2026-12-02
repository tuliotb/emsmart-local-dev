using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class ChargeProviderBuilder : EntityBuilderBase<ChargeProvider>
{
    public ChargeProviderBuilder(BuilderContext context) : base(context)
    {
    }

    public override ChargeProvider BuildDefault()
    {
        var charge = _context.GetRandom<Charge>();
        var provider = _context.GetRandom<Provider>();

        return new ChargeProvider
        {
            Charge = charge,
            ChargeId = charge?.Id ?? 0,
            Provider = provider,
            ProviderId = provider?.Id ?? 0
        };
    }

    public ChargeProviderBuilder WithCharge(Charge charge)
    {
        LazyInit();
        _entity!.Charge = charge;
        _entity!.ChargeId = charge.Id;
        return this;
    }

    public ChargeProviderBuilder WithProvider(Provider provider)
    {
        LazyInit();
        _entity!.Provider = provider;
        _entity!.ProviderId = provider.Id;
        return this;
    }

    public override async Task<ChargeProvider> Build()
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