using System.Text.Json;
using EMSmart.Seeder.Infrastructure;
using EMSmart.Seeder.Model;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;

namespace EMSmart.Seeder.IntegrationTests;

public sealed class ModelGraphEngineTests
{
    [Theory]
    [InlineData("EncounterTag", typeof(EncounterTag))]
    [InlineData("ENCOUNTER_TAG", typeof(EncounterTag))]
    [InlineData("approval_rule", typeof(ApprovalRule))]
    [InlineData("EncounterLabel", typeof(EncounterLabel))]
    public void ResolvesClrAndTableNames(string name, Type expected)
    {
        var (provider, db) = DbContextFactory.Create("Host=localhost;Database=unused;Username=unused");
        using var services = provider;
        var engine = new ModelGraphEngine(new BuilderContext(db));

        Assert.Equal(expected, engine.ResolveEntityType(name).ClrType);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("key")]
    [InlineData("encounterId")]
    public async Task RejectsInvalidOverridesBeforeConnecting(string property)
    {
        var (provider, db) = DbContextFactory.Create("Host=localhost;Database=unused;Username=unused");
        using var services = provider;
        var engine = new ModelGraphEngine(new BuilderContext(db));
        var value = property == "key" ? new string('a', 129) : null;

        var ex = await Assert.ThrowsAsync<SeedValidationException>(() => engine.CreateEntityAsync("EncounterTag",
            new Dictionary<string, JsonElement> { [property] = JsonSerializer.SerializeToElement(value) }));

        Assert.Equal(property, ex.Error.Property, ignoreCase: true);
        Assert.Equal("EncounterTag", ex.Error.Entity);
        if (property == "unknown")
        {
            Assert.Contains("Valid properties:", ex.Message);
            Assert.Contains("EncounterId", ex.Message);
        }
    }

    [Fact]
    public void ConvertsJsonScalarsAndUsesAStableClock()
    {
        var (provider, db) = DbContextFactory.Create("Host=localhost;Database=unused;Username=unused");
        using var services = provider;
        var first = new BuilderContext(db, 1024);
        var second = new BuilderContext(db, 1024);
        var engine = new ModelGraphEngine(first);
        var entity = new EncounterBuilder(first).WithProvider(new Provider { Id = 1 })
            .WithPatient(new Patient { Id = 1 }).BuildWithoutSave();
        var values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""
            {"status":"Approved","dateOfServiceDate":"2026-03-05T10:00:00Z","loadedMileage":"12.5","isMedicallyNecessary":"true"}
            """)!;

        engine.ApplyOverrides(entity, values);

        Assert.Equal(first.Now, second.Now);
        Assert.Equal(DateTimeKind.Utc, first.Now.Kind);
        Assert.Equal("Approved", entity.Status.ToString());
        Assert.Equal(DateTimeKind.Unspecified, entity.DateOfServiceDate!.Value.Kind);
        Assert.Equal(12.5m, entity.LoadedMileage);
        Assert.True(entity.IsMedicallyNecessary);
    }
}
