using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class EncounterTransactionCreditGroupBuilder : EntityBuilderBase<EncounterTransactionCreditGroup>
{
    public EncounterTransactionCreditGroupBuilder(BuilderContext context) : base(context)
    {
    }

    public override EncounterTransactionCreditGroup BuildDefault()
    {
        return new EncounterTransactionCreditGroup
        {
            PostingType = EncounterTransactionCreditGroupPostingType.Bulk,
            EffectiveDate = DateTime.UtcNow.SetKindUnspecified(),
            TotalPaidAmount = _faker.Random.Number(100, 10000),
            EncounterTransactionCreditAttributes = new List<EncounterTransactionCreditAttribute>()
        };
    }

    /// <summary>
    /// Sets the posting type for this credit group.
    /// </summary>
    public EncounterTransactionCreditGroupBuilder WithPostingType(EncounterTransactionCreditGroupPostingType postingType)
    {
        LazyInit();
        _entity!.PostingType = postingType;
        return this;
    }

    /// <summary>
    /// Sets the chosen payor for this credit group.
    /// </summary>
    public EncounterTransactionCreditGroupBuilder WithChosenPayor(Payor payor)
    {
        LazyInit();
        _entity!.ChosenPayor = payor;
        _entity!.ChosenPayorId = payor.Id;
        return this;
    }

    /// <summary>
    /// Sets the chosen credit for this credit group.
    /// </summary>
    public EncounterTransactionCreditGroupBuilder WithChosenCredit(Credit credit)
    {
        LazyInit();
        _entity!.ChosenCredit = credit;
        _entity!.ChosenCreditId = credit.Id;
        return this;
    }

    /// <summary>
    /// Sets the effective date for this credit group.
    /// </summary>
    public EncounterTransactionCreditGroupBuilder WithEffectiveDate(DateTime effectiveDate)
    {
        LazyInit();
        _entity!.EffectiveDate = effectiveDate.SetKindUnspecified();
        return this;
    }

    /// <summary>
    /// Sets the total paid amount for this credit group in cents.
    /// </summary>
    public EncounterTransactionCreditGroupBuilder WithTotalPaidAmount(int amountInCents)
    {
        LazyInit();
        _entity!.TotalPaidAmount = amountInCents;
        return this;
    }

    /// <summary>
    /// Configures as a bulk posting credit group (typical for rule-generated credits).
    /// </summary>
    public EncounterTransactionCreditGroupBuilder AsBulkPosting(int totalAmount)
    {
        return this
            .WithPostingType(EncounterTransactionCreditGroupPostingType.Bulk)
            .WithEffectiveDate(DateTime.UtcNow)
            .WithTotalPaidAmount(totalAmount);
    }
}