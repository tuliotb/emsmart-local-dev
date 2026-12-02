using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;

public class VehicleBuilder : EntityBuilderBase<Vehicle>
{
    public VehicleBuilder(BuilderContext context) : base(context)
    {
    }

    public override Vehicle BuildDefault()
    {
        var vehicleName = "UNIT-" + _faker.Random.Replace("###");
        var provider = _context.GetRandom<Provider>() ?? throw new InvalidOperationException(NoEntitiesFoundMessage<Provider>());

        return new Vehicle
        {
            Name = vehicleName,
            Description = _faker.Lorem.Sentence(),
            Provider = provider,
            VehicleTypeId = _context.GetRandom<VehicleType>()?.Id ?? 0,
            LicenseNumber = _faker.Random.Replace("???-####"),
            LicenseExpiryDate = _faker.Date.Future(2),
            VehicleIdentificationNumber = _faker.Random.Replace("1HGBH##E##MN######"),
            IsEnabled = true
        };
    }

    public override async Task<Vehicle> Build()
    {
        LazyInit();

        // Auto-select required lookup entity if not set
        if (_entity!.VehicleTypeId == 0 && _entity.VehicleType == null)
        {
            var vehicleType = _context.GetRandom<VehicleType>();
            if (vehicleType == null)
            {
                throw new InvalidOperationException(NoEntitiesFoundMessage<VehicleType>());
            }

            _entity.VehicleType = vehicleType;
        }

        return await base.Build();
    }

    public VehicleBuilder WithName(string name)
    {
        LazyInit();
        _entity!.Name = name;
        return this;
    }

    public VehicleBuilder WithProvider(Provider provider)
    {
        LazyInit();
        _entity!.Provider = provider;
        return this;
    }

    public VehicleBuilder Enable() =>
        SetFlag<VehicleBuilder>(e => e.IsEnabled = true);

    public VehicleBuilder Disable() =>
        SetFlag<VehicleBuilder>(e => e.IsEnabled = false);
}