using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class LocationBuilder : EntityBuilderBase<Location>
{
    public LocationBuilder(BuilderContext context) : base(context)
    {
    }

    public override Location BuildDefault()
    {
        var facilityName = _faker.Company.CompanyName() + " Medical Center";
        var locationType = _context.GetRandom<LocationType>();
        if (locationType == null)
        {
            locationType = new LocationTypeBuilder(_context)
                .WithName(_faker.PickRandom(FakerConstants.LocationTypes))
                .BuildWithoutSave();

            _context.Register(locationType);
        }

        return new Location
        {
            Name = facilityName,
            IsGenericFacility = false,
            IsEnabled = true,
            LocationType = locationType,
            PhysicalAddress1 = _faker.Address.StreetAddress(),
            PhysicalCity = _faker.Address.City(),
            PhysicalState = _faker.Random.Enum(UsStateCode.None),
            PhysicalZipCode = _faker.Address.ZipCode(),
            Phone1 = _faker.GeneratePhoneNumber(),
            Npi = _faker.GenerateNpi(),
            ContactName = _faker.Name.FullName()
        };
    }

    public LocationBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    public LocationBuilder WithLocationType(LocationType locationType)
    {
        LazyInit();
        _entity!.LocationTypeId = locationType.Id;
        _entity!.LocationType = locationType;
        return this;
    }

    public override async Task<Location> Build()
    {
        LazyInit();

        // Auto-select LocationType if not set
        if (_entity!.LocationTypeId == 0)
        {
            if (_entity.LocationType != null && _entity.LocationType.Id != 0)
            {
                _entity.LocationTypeId = _entity.LocationType.Id;
            }
            else
            {
                var locationType = _context.GetRandom<LocationType>();
                if (locationType == null)
                {
                    throw new InvalidOperationException(
                        "No location types found. Ensure BasicDataScenario runs first.");
                }

                _entity.LocationTypeId = locationType.Id;
                _entity.LocationType = locationType;
            }
        }

        return await base.Build();
    }
}