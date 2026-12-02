using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class ChargeBuilder : EntityBuilderBase<Charge>
{
    public ChargeBuilder(BuilderContext context) : base(context)
    {
    }

    public override Charge BuildDefault()
    {
        // GeneralDescription and BillingDescription have max length of 32 and must be unique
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

        return new Charge
        {
            HcpcsCodeId = _context.GetRandom<HcpcsCode>()?.Id ?? 0,
            ChargeTypeId = _context.GetRandom<ChargeType>()?.Id ?? 0,
            GeneralDescription = generalDesc,
            BillingDescription = billingDesc,
            SystemCode = _faker.Random.Enum<ChargeSystemCode>(),
            IsEnabled = true,
            IsAppliedToAllProviders = true,
            IsMileageQuantityAutoUpdated = false,
            ChargeCategoryId = _context.GetRandom<ChargeCategory>()?.Id
        };
    }

    public ChargeBuilder WithHcpcsCode(HcpcsCode hcpcsCode)
    {
        LazyInit();
        _entity!.HcpcsCode = hcpcsCode;
        return this;
    }

    public ChargeBuilder WithDescription(string description)
    {
        LazyInit();
        _entity!.GeneralDescription = description;
        _entity!.BillingDescription = description;
        return this;
    }

    public override async Task<Charge> Build()
    {
        LazyInit();

        // Auto-select required lookup entities if not set
        if (_entity!.HcpcsCodeId == 0)
        {
            var hcpcsCode = _context.GetRandom<HcpcsCode>();
            if (hcpcsCode == null)
            {
                throw new InvalidOperationException(NoEntitiesFoundMessage<HcpcsCode>());
            }

            _entity!.HcpcsCode = hcpcsCode;
        }

        if (_entity!.ChargeTypeId == 0)
        {
            var chargeType = _context.GetRandom<ChargeType>();
            if (chargeType == null)
            {
                throw new InvalidOperationException(NoEntitiesFoundMessage<ChargeType>());
            }

            _entity!.ChargeType = chargeType;
        }

        return await base.Build();
    }
}