using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class ChargeBuilder : EntityBuilderBase<Charge>
{
    private static readonly HashSet<string> _mileageHcpcsCodes = new(
        ["A0425", "A0435", "A0436", "A0380", "A0390"],
        StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> _baseRateHcpcsCodes = new(
        ["A0426", "A0427", "A0428", "A0429", "A0430", "A0431", "A0433", "A0434"],
        StringComparer.OrdinalIgnoreCase);

    private bool _systemCodeExplicit;
    private bool _chargeTypeExplicit;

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

    public ChargeBuilder WithSystemCode(ChargeSystemCode systemCode)
    {
        LazyInit();
        _entity!.SystemCode = systemCode;
        _systemCodeExplicit = true;
        return this;
    }

    public ChargeBuilder WithChargeType(ChargeType chargeType)
    {
        LazyInit();
        _entity!.ChargeType = chargeType;
        _entity!.ChargeTypeId = chargeType.Id;
        _chargeTypeExplicit = true;
        return this;
    }

    public override async Task<Charge> Build()
    {
        LazyInit();

        // Auto-select required lookup entities if not set
        if (_entity!.HcpcsCodeId == 0 && _entity.HcpcsCode == null)
        {
            var hcpcsCode = _context.GetRandom<HcpcsCode>();
            if (hcpcsCode == null)
            {
                throw new InvalidOperationException(NoEntitiesFoundMessage<HcpcsCode>());
            }

            _entity!.HcpcsCode = hcpcsCode;
        }

        var hcpcsCodeValue = _entity!.HcpcsCode?.Code ??
            _context.GetCreated<HcpcsCode>().FirstOrDefault(h => h.Id == _entity.HcpcsCodeId)?.Code;
        var inferred = InferSystemCode(hcpcsCodeValue);
        if (!_systemCodeExplicit && inferred is { } systemCode)
        {
            _entity.SystemCode = systemCode;
        }

        if (!_chargeTypeExplicit && inferred is { } inferredCode)
        {
            var preferredTypeName = inferredCode == ChargeSystemCode.Mileage ? "Mileage" : "Base Rate";
            var chargeTypes = _context.GetCreated<ChargeType>();
            var matchingType = chargeTypes.FirstOrDefault(ct =>
                    string.Equals(ct.Name, preferredTypeName, StringComparison.OrdinalIgnoreCase))
                ?? chargeTypes.FirstOrDefault(ct =>
                    ct.Name is not null && ct.Name.StartsWith(preferredTypeName, StringComparison.OrdinalIgnoreCase));
            if (matchingType is not null)
            {
                _entity.ChargeType = matchingType;
                _entity.ChargeTypeId = matchingType.Id;
            }
        }

        if (_entity!.ChargeTypeId == 0 && _entity.ChargeType == null)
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

    internal static ChargeSystemCode? InferSystemCode(string? hcpcsCode)
    {
        if (string.IsNullOrWhiteSpace(hcpcsCode))
        {
            return null;
        }

        if (_mileageHcpcsCodes.Contains(hcpcsCode))
        {
            return ChargeSystemCode.Mileage;
        }

        if (_baseRateHcpcsCodes.Contains(hcpcsCode))
        {
            return ChargeSystemCode.Base_Rate;
        }

        return null;
    }
}