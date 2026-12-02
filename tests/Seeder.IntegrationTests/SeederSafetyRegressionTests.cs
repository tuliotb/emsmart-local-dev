using EMSmart.Seeder.Infrastructure;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;

namespace EMSmart.Seeder.IntegrationTests;

public sealed class SeederSafetyRegressionTests
{
    [Fact]
    public void SeededBuilderContextsAndRunResetProduceSameRandomEncounterFields()
    {
        var (provider, dbContext) = DbContextFactory.Create(
            "Host=localhost;Database=emsmart-local-test;Username=test;Password=test");
        try
        {
            var firstContext = new BuilderContext(dbContext, seed: 24680);
            var independentContext = new BuilderContext(dbContext, seed: 24680);
            var first = Snapshot(new EncounterBuilder(firstContext).BuildWithoutSave());
            var independent = Snapshot(new EncounterBuilder(independentContext).BuildWithoutSave());

            firstContext.ClearCache();
            var reusedAfterReset = Snapshot(new EncounterBuilder(firstContext).BuildWithoutSave());

            Assert.Equal(first, independent);
            Assert.Equal(first, reusedAfterReset);
        }
        finally
        {
            dbContext.Dispose();
            provider.Dispose();
        }
    }

    [Fact]
    public void PatientBuilder_PreservesRequestedStateWithoutCuratedLocalityProfile()
    {
        var unsupportedState = Enum.GetValues<UsStateCode>()
            .First(state => state is not UsStateCode.MN and not UsStateCode.NC and not UsStateCode.TX
                and not UsStateCode.FL and not UsStateCode.GA and not UsStateCode.IL and not UsStateCode.CA
                and not UsStateCode.NY and not UsStateCode.OH and not UsStateCode.AZ);
        var (provider, dbContext) = DbContextFactory.Create(
            "Host=localhost;Database=emsmart-local-test;Username=test;Password=test");
        try
        {
            var patient = new PatientBuilder(new BuilderContext(dbContext, seed: 12345))
                .WithResidenceState(unsupportedState)
                .BuildWithoutSave();

            Assert.Equal(unsupportedState, patient.ResidenceState);
            Assert.Equal("Local City", patient.ResidenceCity);
        }
        finally
        {
            dbContext.Dispose();
            provider.Dispose();
        }
    }

    private static object Snapshot(EMSmartApi.Domain.Entities.Encounter encounter) => new
    {
        encounter.DateOfServiceDate,
        encounter.LoadedMileage,
        encounter.TotalMileage,
        encounter.IncidentNumber,
        encounter.EncounterSequence
    };
}