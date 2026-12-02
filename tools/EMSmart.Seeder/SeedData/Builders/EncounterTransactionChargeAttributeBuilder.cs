using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class EncounterTransactionChargeAttributeBuilder : EntityBuilderBase<EncounterTransactionChargeAttribute>
{
    public EncounterTransactionChargeAttributeBuilder(BuilderContext context) : base(context)
    {
    }

    public override EncounterTransactionChargeAttribute BuildDefault()
    {
        // Note: Foreign keys are inferred by EF Core from navigation properties
        var charge = _context.GetRandom<Charge>();
        var hcpcs = charge?.HcpcsCode?.Code ?? FakerConstants.DefaultHcpcsCode;

        return new EncounterTransactionChargeAttribute
        {
            Quantity = _faker.Random.Decimal(FakerConstants.MinQuantity, FakerConstants.MaxQuantity),
            UnitPrice = _faker.Random.Number(FakerConstants.MinUnitPrice, FakerConstants.MaxUnitPrice),
            Hcpcs = hcpcs
        };
    }

    public EncounterTransactionChargeAttributeBuilder WithTransaction(EncounterTransaction transaction)
    {
        LazyInit();
        _entity!.EncounterTransaction = transaction;
        _entity!.EncounterTransactionId = transaction.Id;
        return this;
    }

    /// <summary>
    /// Sets the encounter transaction by ID.
    /// </summary>
    public EncounterTransactionChargeAttributeBuilder WithTransactionId(int transactionId)
    {
        LazyInit();
        _entity!.EncounterTransactionId = transactionId;
        return this;
    }

    public EncounterTransactionChargeAttributeBuilder WithCharge(Charge charge)
    {
        LazyInit();
        _entity!.Charge = charge;
        _entity!.ChargeId = charge.Id;
        return this;
    }

    /// <summary>
    /// Sets the charge by ID.
    /// </summary>
    public EncounterTransactionChargeAttributeBuilder WithChargeId(int chargeId)
    {
        LazyInit();
        _entity!.ChargeId = chargeId;
        return this;
    }

    public EncounterTransactionChargeAttributeBuilder WithHcpcs(string? hcpcs)
    {
        LazyInit();
        _entity!.Hcpcs = hcpcs;
        return this;
    }

    public EncounterTransactionChargeAttributeBuilder WithQuantity(decimal quantity)
    {
        LazyInit();
        _entity!.Quantity = quantity;
        return this;
    }

    public override async Task<EncounterTransactionChargeAttribute> Build()
    {
        LazyInit();

        // Validate required FKs - both are required per EF config
        if (_entity!.EncounterTransaction == null && _entity.EncounterTransactionId == 0)
        {
            throw new InvalidOperationException(
                "EncounterTransaction must be set. Use WithTransaction() or WithTransactionId().");
        }

        if (_entity!.Charge == null && _entity.ChargeId == 0)
        {
            throw new InvalidOperationException(
                "Charge must be set. Use WithCharge() or WithChargeId().");
        }

        return await base.Build();
    }
}