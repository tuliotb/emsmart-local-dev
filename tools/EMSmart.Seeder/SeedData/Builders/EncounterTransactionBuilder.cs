using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class EncounterTransactionBuilder : EntityBuilderBase<EncounterTransaction>
{
    public EncounterTransactionBuilder(BuilderContext context) : base(context)
    {
    }

    public override EncounterTransaction BuildDefault()
    {
        // Note: Foreign keys are inferred by EF Core from navigation properties
        return new EncounterTransaction
        {
            Type = _faker.PickRandom<EncounterTransactionType>(),
            BalanceAmount = _faker.Random.Number(
                FakerConstants.MinTransactionAmountCents,
                FakerConstants.MaxTransactionAmountCents),
            PostedAtTimestamp = _faker.Date.Recent(FakerConstants.RecentDaysRange / 3).SetKindUnspecified(),
            Status = _faker.Random.Enum<EncounterTransactionStatus>(),
            Category = _faker.PickRandom(EncounterTransactionCategory.Manual, EncounterTransactionCategory.Batch, EncounterTransactionCategory.Auto_Charge),
            IsReversed = false,
            Sequence = _faker.Random.Number(FakerConstants.MinEncounterSequence, FakerConstants.MinUniqueNumberSuffix),
            UserSource = _faker.PickRandom(FakerConstants.UserSources),
            Description = _faker.Lorem.Sentence(5),
            AccountingPeriodId = _context.GetRandom<AccountingPeriod>()?.Id
        };
    }

    public EncounterTransactionBuilder WithEncounter(Encounter encounter)
    {
        LazyInit();
        _entity!.Encounter = encounter;
        _entity!.EncounterId = encounter.Id;
        return this;
    }

    /// <summary>
    /// Sets the encounter by ID.
    /// Use this when you have an encounter ID but not the entity.
    /// </summary>
    public EncounterTransactionBuilder WithEncounterId(int encounterId)
    {
        LazyInit();
        _entity!.EncounterId = encounterId;
        return this;
    }

    public EncounterTransactionBuilder WithType(EncounterTransactionType type)
    {
        LazyInit();
        _entity!.Type = type;
        return this;
    }

    public EncounterTransactionBuilder WithSequence(int sequence)
    {
        LazyInit();
        _entity!.Sequence = sequence;
        return this;
    }

    /// <summary>
    /// Sets the transaction status (Pending or Posted).
    /// Use EncounterTransactionStatus.Posted for charges that can receive credits.
    /// </summary>
    public EncounterTransactionBuilder WithStatus(EncounterTransactionStatus status)
    {
        LazyInit();
        _entity!.Status = status;
        return this;
    }

    /// <summary>
    /// Sets the balance amount in cents.
    /// For charges, this represents the amount that can be credited.
    /// </summary>
    public EncounterTransactionBuilder WithBalanceAmount(int amountInCents)
    {
        LazyInit();
        _entity!.BalanceAmount = amountInCents;
        return this;
    }

    /// <summary>
    /// Sets the IsReversed flag.
    /// Reversed charges are excluded from credit distribution.
    /// </summary>
    public EncounterTransactionBuilder WithIsReversed(bool isReversed)
    {
        LazyInit();
        _entity!.IsReversed = isReversed;
        return this;
    }

    /// <summary>
    /// Sets the accounting period for this transaction.
    /// Required for credit transactions.
    /// </summary>
    public EncounterTransactionBuilder WithAccountingPeriod(AccountingPeriod accountingPeriod)
    {
        LazyInit();
        _entity!.AccountingPeriod = accountingPeriod;
        _entity!.AccountingPeriodId = accountingPeriod.Id;
        return this;
    }

    /// <summary>
    /// Sets the accounting period by ID.
    /// </summary>
    public EncounterTransactionBuilder WithAccountingPeriodId(int? accountingPeriodId)
    {
        LazyInit();
        _entity!.AccountingPeriodId = accountingPeriodId;
        return this;
    }

    /// <summary>
    /// Sets the transaction category (Manual, Automatic, etc.).
    /// </summary>
    public EncounterTransactionBuilder WithCategory(EncounterTransactionCategory category)
    {
        LazyInit();
        _entity!.Category = category;
        return this;
    }

    /// <summary>
    /// Sets the transaction description.
    /// </summary>
    public EncounterTransactionBuilder WithDescription(string description)
    {
        LazyInit();
        _entity!.Description = description;
        return this;
    }

    /// <summary>
    /// Sets the posted timestamp.
    /// </summary>
    public EncounterTransactionBuilder WithPostedAtTimestamp(DateTime timestamp)
    {
        LazyInit();
        _entity!.PostedAtTimestamp = timestamp.SetKindUnspecified();
        return this;
    }

    #region Named Configuration Presets

    /// <summary>
    /// Configures as a posted charge with specified balance.
    /// This is the standard configuration for charges eligible for credits.
    /// </summary>
    public EncounterTransactionBuilder AsPostedCharge(int balanceAmountInCents)
    {
        return this
            .WithType(EncounterTransactionType.Charge)
            .WithStatus(EncounterTransactionStatus.Posted)
            .WithCategory(EncounterTransactionCategory.Manual)
            .WithBalanceAmount(balanceAmountInCents)
            .WithIsReversed(false);
    }

    /// <summary>
    /// Configures as a pending charge (not yet posted).
    /// Pending charges are NOT eligible for credits.
    /// </summary>
    public EncounterTransactionBuilder AsPendingCharge(int balanceAmountInCents)
    {
        return this
            .WithType(EncounterTransactionType.Charge)
            .WithStatus(EncounterTransactionStatus.Pending)
            .WithCategory(EncounterTransactionCategory.Manual)
            .WithBalanceAmount(balanceAmountInCents)
            .WithIsReversed(false);
    }

    /// <summary>
    /// Configures as a reversed charge.
    /// Reversed charges are NOT eligible for credits.
    /// </summary>
    public EncounterTransactionBuilder AsReversedCharge(int balanceAmountInCents)
    {
        return this
            .WithType(EncounterTransactionType.Charge)
            .WithStatus(EncounterTransactionStatus.Posted)
            .WithCategory(EncounterTransactionCategory.Reversal)
            .WithBalanceAmount(balanceAmountInCents)
            .WithIsReversed(true);
    }

    /// <summary>
    /// Configures as a posted credit transaction.
    /// </summary>
    public EncounterTransactionBuilder AsPostedCredit(int balanceAmountInCents)
    {
        return this
            .WithType(EncounterTransactionType.Credit)
            .WithStatus(EncounterTransactionStatus.Posted)
            .WithCategory(EncounterTransactionCategory.Manual)
            .WithBalanceAmount(balanceAmountInCents)
            .WithIsReversed(false);
    }

    #endregion

    public override async Task<EncounterTransaction> Build()
    {
        LazyInit();

        // Validate required FK - EncounterId is required per EF config
        if (_entity!.Encounter == null && _entity.EncounterId == 0)
        {
            throw new InvalidOperationException(
                "Encounter must be set on EncounterTransaction. Use WithEncounter() or WithEncounterId().");
        }

        if ((_entity!.AccountingPeriod == null && _entity.AccountingPeriodId == null) ||
            _entity.AccountingPeriodId == 0)
        {
            var accountingPeriod = _context.GetRandom<AccountingPeriod>();
            if (accountingPeriod == null)
            {
                var provider = _context.GetRandom<Provider>();
                if (provider == null)
                {
                    throw new InvalidOperationException(NoEntitiesFoundMessage<Provider>());
                }

                accountingPeriod = await new AccountingPeriodBuilder(_context)
                    .WithProvider(provider)
                    .Open()
                    .Build();
            }

            _entity!.AccountingPeriod = accountingPeriod;
        }

        return await base.Build();
    }
}