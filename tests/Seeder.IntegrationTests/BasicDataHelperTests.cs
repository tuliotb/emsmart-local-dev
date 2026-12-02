using EMSmart.Seeder.Infrastructure;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence;
using EMSmartApi.Infrastructure.Persistence.Interceptors;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Scenarios;
using Microsoft.EntityFrameworkCore;

namespace EMSmart.Seeder.IntegrationTests;

public sealed class BasicDataHelperTests
{
    [Fact]
    public async Task EnsuresMissingTablesWithoutReinsertingAPartialBaseline()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(), settings => settings.EnableNullChecks(false)).Options;
        var interceptor = new AuditableEntitySaveChangesInterceptor(new SeederIdentityService(), new SeederDateTimeService());
        await using var db = new ReferenceDataContext(options, interceptor);
        var existing = new ProcessingCenter { Name = "Existing Processing Center", IsEnabled = true };
        db.ProcessingCenters.Add(existing);
        await db.SaveChangesAsync();

        var first = new BuilderContext(db, seed: 12345);
        await BasicDataHelper.EnsureAsync(first);
        var counts = first.GetCreatedCounts();
        Assert.Empty(db.Providers);
        Assert.Same(existing, Assert.Single(db.ProcessingCenters));
        Assert.NotEmpty(db.Charges);
        Assert.NotEmpty(db.Payors);
        Assert.NotEmpty(db.LevelsOfService);
        Assert.NotEmpty(db.Tracks);
        Assert.NotEmpty(db.ResponseTypes);
        Assert.NotEmpty(db.LocationTypes);
        Assert.NotEmpty(db.EncounterNoteCategories);

        var second = new BuilderContext(db, seed: 12345);
        await new BasicDataScenario(second).Execute();
        await BasicDataHelper.EnsureAsync(second);

        Assert.Same(existing, Assert.Single(second.GetCreated<ProcessingCenter>()));
        Assert.Equal(counts.OrderBy(pair => pair.Key), second.GetCreatedCounts().OrderBy(pair => pair.Key));
        Assert.Empty(db.Providers);
    }

    private sealed class ReferenceDataContext(DbContextOptions<ApplicationDbContext> options,
        AuditableEntitySaveChangesInterceptor interceptor)
        : ApplicationDbContext(options, interceptor, new SeederDbConnectionProvider(""))
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            // Keep the production mappings involved in reference seeding.
            // Other entities use PostgreSQL-specific types that InMemory cannot map.
            var referenceTypes = new HashSet<Type>
            {
                typeof(Provider), typeof(ProcessingCenter), typeof(Track), typeof(Step), typeof(TrackStepConfiguration),
                typeof(LevelOfService), typeof(ResponseType), typeof(EncounterNoteCategory), typeof(LocationType),
                typeof(ChargeType), typeof(PayorType), typeof(PayorFinancialClass), typeof(TaxonomyCode), typeof(EPcrVendor),
                typeof(VehicleType), typeof(ChargeCategory), typeof(ParentPayorOrganization), typeof(CollectionAgency),
                typeof(Clearinghouse), typeof(SubmissionType), typeof(RemarkCode), typeof(HcpcsCode), typeof(Diagnosis),
                typeof(Charge), typeof(Payor), typeof(PayorClearinghouse), typeof(ChargePayorSetting), typeof(Credit)
            };
            foreach (var type in modelBuilder.Model.GetEntityTypes().Select(entity => entity.ClrType).ToArray())
            {
                if (!referenceTypes.Contains(type))
                {
                    modelBuilder.Ignore(type);
                }
            }
        }
    }
}
