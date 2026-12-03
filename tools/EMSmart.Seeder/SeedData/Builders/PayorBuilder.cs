using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class PayorBuilder : EntityBuilderBase<Payor>
{
    public PayorBuilder(BuilderContext context) : base(context)
    {
    }

    public override Payor BuildDefault()
    {
        var insuranceName = _faker.Company.CompanyName() + " Insurance";

        return new Payor
        {
            InternalName = insuranceName,
            ExternalName = insuranceName,
            EffectiveOnDate = _faker.Date.Past(5).SetKindUnspecified(),
            EffectiveUntilDate = _faker.Date.Future(10).SetKindUnspecified(),
            PayorTypeId = _context.GetRandom<PayorType>()?.Id ?? 0,
            PayorFinancialClassId = _context.GetRandom<PayorFinancialClass>()?.Id ?? 0,
            PayorParentOrganizationId = _context.GetRandom<ParentPayorOrganization>()?.Id,
            PrimaryAddress1 = _faker.Address.StreetAddress(),
            PrimaryCity = _faker.Address.City(),
            PrimaryState = _faker.Random.Enum(UsStateCode.None),
            PrimaryZipCode = _faker.Address.ZipCode(),
            PrimaryContactName = _faker.Name.FullName(),
            PrimaryPhone1 = _faker.GeneratePhoneNumber(),
            IsPolicyNumberMaskApplied = false,
            IsAdvancedVerificationRequired = false,
            IsSelfPay = false,
            IsPolicyNumberRequired = true,
            IsPolicyNumberUnique = false,
            IsGuarantorRequired = false,
            IsReleaseSignatureInformationRequired = true,
            IsAssignmentBenefitsSignatureRequired = true,
            IsDefaultAssignmentPaymentAccepted = true,
            IsPriorAuthorizationRequired = false,
            IsFractionalMileageAccepted = true,
            IntegrationId = _faker.Random.Number(1000, 9999),
            PrimaryProfessionalTrackId = _context.GetRandom<Track>()?.Id,
            SecondaryProfessionalTrackId = _context.GetRandom<Track>()?.Id,
            PrimaryInstitutionalTrackId = _context.GetRandom<Track>()?.Id,
            SecondaryInstitutionalTrackId = _context.GetRandom<Track>()?.Id
        };
    }

    public PayorBuilder WithExternalName(string externalName)
    {
        LazyInit();
        _entity!.ExternalName = externalName;
        return this;
    }

    public PayorBuilder WithInternalName(string internalName)
    {
        LazyInit();
        _entity!.InternalName = internalName;
        return this;
    }

    public PayorBuilder WithPayorType(PayorType payorType)
    {
        LazyInit();
        _entity!.PayorType = payorType;
        _entity.PayorTypeId = payorType.Id;
        return this;
    }

    public PayorBuilder WithIsSelfPay(bool isSelfPay = true)
    {
        LazyInit();
        _entity!.IsSelfPay = isSelfPay;
        return this;
    }

    public PayorBuilder WithFinancialClass(PayorFinancialClass financialClass)
    {
        LazyInit();
        _entity!.PayorFinancialClass = financialClass;
        _entity.PayorFinancialClassId = financialClass.Id;
        return this;
    }

    /// <summary>
    /// Sets the primary professional billing track.
    /// </summary>
    public PayorBuilder WithPrimaryProfessionalTrack(Track track)
    {
        LazyInit();
        _entity!.PrimaryProfessionalTrack = track;
        _entity!.PrimaryProfessionalTrackId = track.Id;
        return this;
    }

    /// <summary>
    /// Sets the secondary professional billing track.
    /// </summary>
    public PayorBuilder WithSecondaryProfessionalTrack(Track track)
    {
        LazyInit();
        _entity!.SecondaryProfessionalTrack = track;
        _entity!.SecondaryProfessionalTrackId = track.Id;
        return this;
    }

    /// <summary>
    /// Sets the primary institutional billing track.
    /// </summary>
    public PayorBuilder WithPrimaryInstitutionalTrack(Track track)
    {
        LazyInit();
        _entity!.PrimaryInstitutionalTrack = track;
        _entity!.PrimaryInstitutionalTrackId = track.Id;
        return this;
    }

    /// <summary>
    /// Sets the secondary institutional billing track.
    /// </summary>
    public PayorBuilder WithSecondaryInstitutionalTrack(Track track)
    {
        LazyInit();
        _entity!.SecondaryInstitutionalTrack = track;
        _entity!.SecondaryInstitutionalTrackId = track.Id;
        return this;
    }

    public override async Task<Payor> Build()
    {
        LazyInit();

        // Auto-select required lookup entities if not set
        if (_entity!.PayorType is null && _entity.PayorTypeId == 0)
        {
            var payorType = _context.GetRandom<PayorType>();
            if (payorType == null)
            {
                throw new InvalidOperationException(NoEntitiesFoundMessage<PayorType>());
            }

            _entity!.PayorType = payorType;
        }

        if (_entity!.PayorFinancialClass is null && _entity.PayorFinancialClassId == 0)
        {
            var financialClass = _context.GetRandom<PayorFinancialClass>();
            if (financialClass == null)
            {
                throw new InvalidOperationException(NoEntitiesFoundMessage<PayorFinancialClass>());
            }

            _entity!.PayorFinancialClass = financialClass;
        }

        return await base.Build();
    }
}