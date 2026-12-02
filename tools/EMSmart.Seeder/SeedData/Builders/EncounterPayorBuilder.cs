using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class EncounterPayorBuilder : EntityBuilderBase<EncounterPayor>
{
    public EncounterPayorBuilder(BuilderContext context) : base(context)
    {
    }

    public override EncounterPayor BuildDefault()
    {
        var encounter = _context.GetRandom<Encounter>();
        var payor = _context.GetRandom<Payor>();
        var now = DateTime.UtcNow.SetKindUnspecified();

        return new EncounterPayor
        {
            Encounter = encounter,
            EncounterId = encounter?.Id ?? 0,
            Payor = payor,
            PayorId = payor?.Id ?? 0,
            Order = 1,
            CreatedAtTimestamp = now,
            UpdatedAtTimestamp = now
        };
    }

    public EncounterPayorBuilder WithEncounter(Encounter encounter)
    {
        LazyInit();
        _entity!.Encounter = encounter;
        _entity!.EncounterId = encounter.Id;
        return this;
    }

    public EncounterPayorBuilder WithPayor(Payor payor)
    {
        LazyInit();
        _entity!.Payor = payor;
        _entity!.PayorId = payor.Id;
        return this;
    }

    public EncounterPayorBuilder WithOrder(int order)
    {
        LazyInit();
        _entity!.Order = order;
        return this;
    }

    public override async Task<EncounterPayor> Build()
    {
        LazyInit();

        if (_entity!.Encounter == null && _entity.EncounterId == 0)
        {
            var encounter = _context.GetRandom<Encounter>()
                ?? throw new InvalidOperationException(NoEntitiesFoundMessage<Encounter>());
            _entity.Encounter = encounter;
        }

        if (_entity!.Payor == null && _entity.PayorId == 0)
        {
            var payor = _context.GetRandom<Payor>()
                ?? throw new InvalidOperationException(NoEntitiesFoundMessage<Payor>());
            _entity.Payor = payor;
        }

        _entity!.CreatedAtTimestamp ??= DateTime.UtcNow.SetKindUnspecified();
        _entity.UpdatedAtTimestamp ??= _entity.CreatedAtTimestamp;

        return await base.Build();
    }
}