using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class EncounterTransactionCreditAttributeBuilder : EntityBuilderBase<EncounterTransactionCreditAttribute>
{
    public EncounterTransactionCreditAttributeBuilder(BuilderContext context) : base(context)
    {
    }

    public override EncounterTransactionCreditAttribute BuildDefault()
    {
        return new EncounterTransactionCreditAttribute
        {
            Amount = _faker.Random.Number(100, 10000),
            CreatedAtTimestamp = DateTime.UtcNow.SetKindUnspecified(),
            UpdatedAtTimestamp = DateTime.UtcNow.SetKindUnspecified()
        };
    }

    /// <summary>
    /// Sets the credit transaction this attribute belongs to.
    /// </summary>
    public EncounterTransactionCreditAttributeBuilder WithTransaction(EncounterTransaction transaction)
    {
        LazyInit();
        _entity!.EncounterTransaction = transaction;
        _entity!.EncounterTransactionId = transaction.Id;
        return this;
    }

    /// <summary>
    /// Sets the charge transaction this credit is applied to.
    /// This links the credit to a specific charge.
    /// </summary>
    public EncounterTransactionCreditAttributeBuilder WithChargeTransaction(EncounterTransaction chargeTransaction)
    {
        LazyInit();
        _entity!.ChargeEncounterTransaction = chargeTransaction;
        _entity!.ChargeEncounterTransactionId = chargeTransaction.Id;
        return this;
    }

    /// <summary>
    /// Sets the charge transaction ID this credit is applied to.
    /// </summary>
    public EncounterTransactionCreditAttributeBuilder WithChargeTransactionId(int chargeTransactionId)
    {
        LazyInit();
        _entity!.ChargeEncounterTransactionId = chargeTransactionId;
        return this;
    }

    /// <summary>
    /// Sets the credit entity.
    /// </summary>
    public EncounterTransactionCreditAttributeBuilder WithCredit(Credit credit)
    {
        LazyInit();
        _entity!.Credit = credit;
        _entity!.CreditId = credit.Id;
        return this;
    }

    /// <summary>
    /// Sets the credit amount in cents.
    /// </summary>
    public EncounterTransactionCreditAttributeBuilder WithAmount(int amountInCents)
    {
        LazyInit();
        _entity!.Amount = amountInCents;
        return this;
    }

    /// <summary>
    /// Sets the payor for this credit.
    /// </summary>
    public EncounterTransactionCreditAttributeBuilder WithPayor(Payor payor)
    {
        LazyInit();
        _entity!.Payor = payor;
        _entity!.PayorId = payor.Id;
        return this;
    }

    /// <summary>
    /// Sets the credit group.
    /// </summary>
    public EncounterTransactionCreditAttributeBuilder WithCreditGroup(EncounterTransactionCreditGroup creditGroup)
    {
        LazyInit();
        _entity!.EncounterTransactionCreditGroup = creditGroup;
        _entity!.EncounterTransactionCreditGroupId = creditGroup.Id;
        return this;
    }
}