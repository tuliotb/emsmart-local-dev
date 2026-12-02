using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class CreditBuilder : EntityBuilderBase<Credit>
{
    public CreditBuilder(BuilderContext context) : base(context)
    {
    }

    public override Credit BuildDefault()
    {
        // GeneralDescription has max length of 32 and should be unique
        var generalDesc = _faker.Commerce.ProductName() + " " + _faker.Random.AlphaNumeric(4);
        if (generalDesc.Length > 32)
        {
            generalDesc = generalDesc.Substring(0, 32);
        }

        var billingDesc = _faker.Commerce.Product() + " " + _faker.Random.AlphaNumeric(4);
        if (billingDesc.Length > 32)
        {
            billingDesc = billingDesc.Substring(0, 32);
        }

        return new Credit
        {
            GeneralDescription = generalDesc,
            BillingDescription = billingDesc,
            CreditTypeId = _context.GetRandom<CreditType>()?.Id,
            AdjustmentType = _faker.Random.Enum<CreditAdjustmentType>(),
            IsEnabled = true
        };
    }

    /// <summary>
    /// Sets the GeneralDescription (used for credit matching by name).
    /// </summary>
    public CreditBuilder WithName(string name)
    {
        LazyInit();
        _entity!.GeneralDescription = name;
        _entity!.BillingDescription = name;
        return this;
    }

    /// <summary>
    /// Sets both GeneralDescription and BillingDescription.
    /// </summary>
    public CreditBuilder WithDescriptions(string generalDescription, string billingDescription)
    {
        LazyInit();
        _entity!.GeneralDescription = generalDescription;
        _entity!.BillingDescription = billingDescription;
        return this;
    }

    /// <summary>
    /// Sets the credit type.
    /// </summary>
    public CreditBuilder WithCreditType(CreditType creditType)
    {
        LazyInit();
        _entity!.CreditType = creditType;
        _entity!.CreditTypeId = creditType.Id;
        return this;
    }

    /// <summary>
    /// Sets the adjustment type.
    /// </summary>
    public CreditBuilder WithAdjustmentType(CreditAdjustmentType adjustmentType)
    {
        LazyInit();
        _entity!.AdjustmentType = adjustmentType;
        return this;
    }

    /// <summary>
    /// Enables this credit.
    /// </summary>
    public CreditBuilder Enable() =>
        SetFlag<CreditBuilder>(e => e.IsEnabled = true);

    /// <summary>
    /// Disables this credit.
    /// </summary>
    public CreditBuilder Disable() =>
        SetFlag<CreditBuilder>(e => e.IsEnabled = false);

    public override async Task<Credit> Build()
    {
        LazyInit();

        // Auto-select required lookup entity if not set
        if ((_entity!.CreditTypeId == null || _entity.CreditTypeId == 0) && _entity.CreditType == null)
        {
            var creditType = _context.GetRandom<CreditType>();
            if (creditType == null)
            {
                throw new InvalidOperationException(NoEntitiesFoundMessage<CreditType>());
            }

            _entity.CreditType = creditType;
        }

        return await base.Build();
    }

    #region Named Configuration Presets

    /// <summary>
    /// Creates a "Manual C/A - Medicaid" credit for Medicaid contractual adjustments.
    /// This is commonly used in Post_Track_Change rules for Medicaid write-offs.
    /// </summary>
    public CreditBuilder AsManualContractualAllowanceMedicaid()
    {
        return this
            .WithName("Manual C/A - Medicaid")
            .WithAdjustmentType(CreditAdjustmentType.Manual_Contractual_Allowance)
            .Enable();
    }

    /// <summary>
    /// Creates a "Contractual Adjustment" credit for general contractual adjustments.
    /// </summary>
    public CreditBuilder AsContractualAdjustment()
    {
        return this
            .WithName("Contractual Adjustment")
            .WithAdjustmentType(CreditAdjustmentType.Manual_Contractual_Allowance)
            .Enable();
    }

    /// <summary>
    /// Creates a "Write-off" credit for bad debt write-offs.
    /// </summary>
    public CreditBuilder AsWriteOff()
    {
        return this
            .WithName("Write-off")
            .WithAdjustmentType(CreditAdjustmentType.Write_Off)
            .Enable();
    }

    /// <summary>
    /// Creates a "Bad Debt" credit for uncollectible accounts.
    /// </summary>
    public CreditBuilder AsBadDebt()
    {
        return this
            .WithName("Bad Debt")
            .WithAdjustmentType(CreditAdjustmentType.Write_Off)
            .Enable();
    }

    /// <summary>
    /// Creates a "Subscriber Allowance" credit for patient responsibility adjustments.
    /// </summary>
    public CreditBuilder AsSubscriberAllowance()
    {
        return this
            .WithName("Subscriber Allowance")
            .WithAdjustmentType(CreditAdjustmentType.Manual_Contractual_Allowance)
            .Enable();
    }

    #endregion
}