using System.Text.RegularExpressions;
using EMSmart.Seeder.Infrastructure;
using EMSmart.Seeder.Models;
using EMSmart.Seeder.Scenarios;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Abstractions;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Presets;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.ReferenceData;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Registry;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace EMSmart.Seeder.IntegrationTests;

public sealed class SeederDatabaseIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithDatabase("emsmart-seeder-tests")
        .WithUsername("postgres")
        .WithPassword("root123")
        .WithImage("postgres:16.2-bookworm")
        .Build();

    private string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            await context.Database.MigrateAsync();
            if (context.Database.GetDbConnection() is NpgsqlConnection npgsqlConnection)
            {
                if (npgsqlConnection.State != System.Data.ConnectionState.Open)
                {
                    await npgsqlConnection.OpenAsync();
                }

                await using (var marker = new NpgsqlCommand($"ALTER DATABASE \"{npgsqlConnection.Database}\" SET emsmart.seeder_target = 'local-v1'", npgsqlConnection))
                {
                    await marker.ExecuteNonQueryAsync();
                }
                npgsqlConnection.ReloadTypes();
            }
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    public async Task DisposeAsync()
    {
        await _container.DisposeAsync();
    }

    [Fact]
    public async Task CuratedReferenceDataProfile_ImportsIdempotently_RemapsFks_AndRegistersEntities()
    {
        var firstCounts = await ImportReferenceDataAndGetCounts();
        var secondCounts = await ImportReferenceDataAndGetCounts();

        Assert.Equal(firstCounts, secondCounts);

        var profile = ReferenceDataProfileLoader.Load("local-default");
        Assert.InRange(firstCounts.Payors, 10, profile.Tables["payor"].MaxRows!.Value);
        Assert.InRange(firstCounts.Diagnoses, 50, profile.Tables["diagnosis"].MaxRows!.Value);
        Assert.InRange(firstCounts.Charges, 15, profile.Tables["charge"].MaxRows!.Value);
        Assert.InRange(firstCounts.Tracks, 10, profile.Tables["track"].MaxRows!.Value + 2); // Standard/Review fallback tracks may be added for legacy scenarios.
        Assert.InRange(firstCounts.TrackStepConfigurations, 5, profile.Tables["track_step_configuration"].MaxRows!.Value);
        Assert.True(firstCounts.WarningCount > 0);

        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            var billPatient = await context.Payors.SingleAsync(p => p.InternalName == "BILL PATIENT");
            Assert.NotEqual(2354, billPatient.Id); // source stage PK is mapped, not preserved
            Assert.True(await context.Payors.AnyAsync(p => p.InternalName == "NC MEDICARE"));
            Assert.True(await context.Payors.AnyAsync(p => p.InternalName == "NC MEDICAID"));
            Assert.False(await context.Payors.AnyAsync(p => p.InternalName == "MEDICARE"));
            Assert.False(await context.Payors.AnyAsync(p => p.InternalName == "MEDICAID"));

            Assert.False(await context.Charges.AnyAsync(c => !context.HcpcsCodes.Any(h => h.Id == c.HcpcsCodeId)));
            Assert.False(await context.Charges.AnyAsync(c => !context.ChargeTypes.Any(ct => ct.Id == c.ChargeTypeId)));
            Assert.False(await context.Charges.AnyAsync(c => c.ChargeCategoryId != null && !context.ChargeCategories.Any(cc => cc.Id == c.ChargeCategoryId)));
            Assert.False(await context.Payors.AnyAsync(p => !context.PayorTypes.Any(pt => pt.Id == p.PayorTypeId)));
            Assert.False(await context.Payors.AnyAsync(p => !context.PayorFinancialClasses.Any(pfc => pfc.Id == p.PayorFinancialClassId)));
            Assert.False(await context.Payors.AnyAsync(p => p.PrimaryProfessionalTrackId != null && !context.Tracks.Any(t => t.Id == p.PrimaryProfessionalTrackId)));
            Assert.False(await context.Payors.AnyAsync(p => p.SecondaryProfessionalTrackId != null && !context.Tracks.Any(t => t.Id == p.SecondaryProfessionalTrackId)));
            Assert.False(await context.Payors.AnyAsync(p => p.PrimaryInstitutionalTrackId != null && !context.Tracks.Any(t => t.Id == p.PrimaryInstitutionalTrackId)));
            Assert.False(await context.Payors.AnyAsync(p => p.SecondaryInstitutionalTrackId != null && !context.Tracks.Any(t => t.Id == p.SecondaryInstitutionalTrackId)));
            Assert.False(await context.Tracks.AnyAsync(t => t.NextTrackId != null && !context.Tracks.Any(next => next.Id == t.NextTrackId)));
            Assert.False(await context.TrackStepConfigurations.AnyAsync(tsc => !context.Tracks.Any(t => t.Id == tsc.TrackId)));
            Assert.False(await context.TrackStepConfigurations.AnyAsync(tsc => tsc.StepId != null && !context.Steps.Any(s => s.Id == tsc.StepId)));
            Assert.False(await context.PayorClearinghouses.AnyAsync(pch => !context.Payors.Any(p => p.Id == pch.PayorId)));
            Assert.False(await context.PayorClearinghouses.AnyAsync(pch => !context.Clearinghouses.Any(ch => ch.Id == pch.ClearinghouseId)));
            Assert.False(await context.PayorClearinghouses.AnyAsync(pch => pch.PrimaryProfessionalTrackId != null && !context.Tracks.Any(t => t.Id == pch.PrimaryProfessionalTrackId)));
            Assert.False(await context.PayorClearinghouses.AnyAsync(pch => pch.SecondaryProfessionalTrackId != null && !context.Tracks.Any(t => t.Id == pch.SecondaryProfessionalTrackId)));
            Assert.False(await context.PayorClearinghouses.AnyAsync(pch => pch.PrimaryInstitutionalTrackId != null && !context.Tracks.Any(t => t.Id == pch.PrimaryInstitutionalTrackId)));
            Assert.False(await context.PayorClearinghouses.AnyAsync(pch => pch.SecondaryInstitutionalTrackId != null && !context.Tracks.Any(t => t.Id == pch.SecondaryInstitutionalTrackId)));
            Assert.False(await context.ChargePayorSettings.AnyAsync(cps => !context.Charges.Any(c => c.Id == cps.ChargeId) || !context.Payors.Any(p => p.Id == cps.PayorId)));
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    [Fact]
    public void PatientBuilder_DefaultsUseRealisticFakeContactData()
    {
        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            var builderContext = new BuilderContext(context, seed: 12345);
            var patient = new PatientBuilder(builderContext)
                .WithResidenceState(UsStateCode.MN)
                .BuildWithoutSave();

            Assert.DoesNotContain("Test", patient.FirstName, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Patient", patient.LastName, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(UsStateCode.MN, patient.ResidenceState);
            Assert.Equal("Minneapolis", patient.ResidenceCity);
            Assert.StartsWith("554", patient.ResidenceZipCode);
            Assert.Matches(new Regex(@"^\([2-9]\d{2}\) [2-9]\d{2}-\d{4}$"), patient.ResidencePhoneNumber!);
            Assert.EndsWith("@example.test", patient.Email);
        }
        finally
        {
            context.Dispose();
            provider.Dispose();
        }
    }

    [Fact]
    public async Task CuratedReferenceDataProfile_RejectsCaseMismatchedChargePayorSettingOverrideHcpcsCode()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "emsmart-reference-data-" + Guid.NewGuid().ToString("N"));
        try
        {
            var localDefault = ReferenceDataProfileLoader.Load("local-default");
            var sourceDirectory = ReferenceDataProfileLoader.ResolveSourceDirectory(localDefault);
            var tempSourceDirectory = Path.Combine(tempRoot, "reference-data");
            Directory.CreateDirectory(tempSourceDirectory);

            foreach (var file in Directory.GetFiles(sourceDirectory, "*.json"))
            {
                File.Copy(file, Path.Combine(tempSourceDirectory, Path.GetFileName(file)), overwrite: true);
            }
            File.WriteAllText(Path.Combine(tempSourceDirectory, "manifest.json"), "{\"exportVersion\": \"test\"}");

            var chargePayorSettingsPath = Path.Combine(tempSourceDirectory, "charge_payor_setting.json");
            var chargePayorSettingsJson = File.ReadAllText(chargePayorSettingsPath)
                .Replace("\"override_hcpcs_code\": \"A0429\"", "\"override_hcpcs_code\": \"a0429\"", StringComparison.Ordinal);
            File.WriteAllText(chargePayorSettingsPath, chargePayorSettingsJson);

            var profilePath = Path.Combine(tempRoot, "empty-override-profile.json");
            File.WriteAllText(profilePath, """
            {
              "name": "empty-override-test",
              "version": "local-default-empty-override-test",
              "description": "Test profile that permits an empty charge_payor_setting override_hcpcs_code.",
              "sourceDirectory": "SOURCE_DIRECTORY",
              "excludeNamePatterns": ["test", "zzz", "do not use", "invalid", "disabled", "obsolete"],
              "tables": {
                "payor_modifier_override": {
                  "skip": true,
                  "skipReason": "location_type is not included in the current reference export."
                }
              }
            }
            """.Replace("SOURCE_DIRECTORY", tempSourceDirectory.Replace("\\", "\\\\"), StringComparison.Ordinal));

            var (provider, context) = DbContextFactory.Create(ConnectionString);
            try
            {
                var builderContext = new BuilderContext(context, seed: 97531);
                var runContext = new SeedRunContext(
                    builderContext,
                    fakerSeed: 97531,
                    tenant: "EMS|MC",
                    mode: SeedRunMode.Upsert,
                    runKey: "empty-override-test",
                    parameters: new Dictionary<string, object?>
                    {
                        ["referenceDataProfile"] = profilePath
                    });

                await BasicDataHelper.EnsureAsync(runContext);

                Assert.False(await context.ChargePayorSettings.AnyAsync(cps => cps.OverrideHcpcsCode == "a0429"));
                Assert.Contains(runContext.Warnings, warning => warning.Contains("override-hcpcs-code-not-found", StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                await context.DisposeAsync();
                await provider.DisposeAsync();
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task CuratedReferenceDataProfile_SkipsDiagnosisRowsWithoutDescriptions()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "emsmart-reference-data-" + Guid.NewGuid().ToString("N"));
        try
        {
            var localDefault = ReferenceDataProfileLoader.Load("local-default");
            var sourceDirectory = ReferenceDataProfileLoader.ResolveSourceDirectory(localDefault);
            var tempSourceDirectory = Path.Combine(tempRoot, "reference-data");
            Directory.CreateDirectory(tempSourceDirectory);

            foreach (var file in Directory.GetFiles(sourceDirectory, "*.json"))
            {
                File.Copy(file, Path.Combine(tempSourceDirectory, Path.GetFileName(file)), overwrite: true);
            }

            var diagnosisPath = Path.Combine(tempSourceDirectory, "diagnosis.json");
            var diagnosisJson = File.ReadAllText(diagnosisPath)
                .Replace("\"description\": \"Essential hypertension\"", "\"description\": \"\"", StringComparison.Ordinal);
            File.WriteAllText(diagnosisPath, diagnosisJson);

            var profilePath = Path.Combine(tempRoot, "missing-diagnosis-description-profile.json");
            File.WriteAllText(profilePath, """
            {
              "name": "missing-diagnosis-description-test",
              "version": "local-default-missing-diagnosis-description-test",
              "description": "Test profile that skips diagnosis rows without descriptions.",
              "sourceDirectory": "SOURCE_DIRECTORY",
              "excludeNamePatterns": ["test", "zzz", "do not use", "invalid", "disabled", "obsolete"],
              "tables": {
                "payor_modifier_override": {
                  "skip": true,
                  "skipReason": "location_type is not included in the current reference export."
                }
              }
            }
            """.Replace("SOURCE_DIRECTORY", tempSourceDirectory.Replace("\\", "\\\\"), StringComparison.Ordinal));

            var (provider, context) = DbContextFactory.Create(ConnectionString);
            try
            {
                var builderContext = new BuilderContext(context, seed: 86420);
                var runContext = new SeedRunContext(
                    builderContext,
                    fakerSeed: 86420,
                    tenant: "EMS|MC",
                    mode: SeedRunMode.Upsert,
                    runKey: "missing-diagnosis-description-test",
                    parameters: new Dictionary<string, object?>
                    {
                        ["referenceDataProfile"] = profilePath
                    });

                await BasicDataHelper.EnsureAsync(runContext);

                Assert.DoesNotContain(await context.Diagnoses.ToListAsync(), diagnosis => string.IsNullOrWhiteSpace(diagnosis.Description));
                Assert.Contains(runContext.Warnings, warning => warning.Contains("diagnosis:missing-description", StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                await context.DisposeAsync();
                await provider.DisposeAsync();
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task PatientPresets_CoverageMatchesAgeProfile_WithReferenceData()
    {
        await ImportReferenceDataAndGetCounts();

        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            var builderContext = new BuilderContext(context, seed: 11223);
            await BasicDataHelper.RegisterExistingReferenceData(builderContext);

            var geriatric = await (await new PatientBuilder(builderContext)
                    .ApplyGeriatricMedicareProfile(UsStateCode.NC))
                .Build();
            var pediatric = await (await new PatientBuilder(builderContext)
                    .ApplyPediatricMedicaidProfile(UsStateCode.NC))
                .Build();

            var geriatricPayor = await context.PatientCoverages
                .Where(pc => pc.PatientId == geriatric.Id && pc.Order == 1)
                .Join(context.Payors, pc => pc.PayorId, p => p.Id, (_, p) => p.InternalName)
                .SingleAsync();
            var pediatricPayor = await context.PatientCoverages
                .Where(pc => pc.PatientId == pediatric.Id && pc.Order == 1)
                .Join(context.Payors, pc => pc.PayorId, p => p.Id, (_, p) => p.InternalName)
                .SingleAsync();

            Assert.Equal(UsStateCode.NC, geriatric.ResidenceState);
            Assert.Equal(UsStateCode.NC, pediatric.ResidenceState);
            Assert.Contains("MEDICARE", geriatricPayor, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("MEDICAID", pediatricPayor, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    [Fact]
    public async Task RealisticPopulationScenario_WithReferenceData_CreatesGeographicPatientsAndUsesImportedEntities()
    {
        var parameters = new Dictionary<string, object?>
        {
            ["encounterCount"] = 20,
            ["mixStrategy"] = "Diverse",
            ["referenceDataProfile"] = "local-default",
            ["geographicDistribution"] = true
        };

        await RunScenario("realistic-population", SeedRunMode.Upsert, parameters);

        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            var encounterIds = await context.Encounters
                .Where(e => e.LegacyAccountId != null && e.LegacyAccountId.StartsWith("SEED-RP-v1-"))
                .Select(e => e.Id)
                .ToListAsync();

            Assert.Equal(20, encounterIds.Count);

            var states = await context.Encounters
                .Where(e => encounterIds.Contains(e.Id))
                .Where(e => e.PatientId != null)
                .Join(context.Patients, e => e.PatientId!.Value, p => p.Id, (_, p) => p.ResidenceState)
                .Distinct()
                .ToListAsync();
            Assert.True(states.Count >= 4, $"Expected at least 4 patient states, found {string.Join(", ", states)}");

            var payorNames = await context.Encounters
                .Where(e => encounterIds.Contains(e.Id))
                .Where(e => e.PrimaryPayorId != null)
                .Join(context.Payors, e => e.PrimaryPayorId!.Value, p => p.Id, (_, p) => p.InternalName)
                .Distinct()
                .ToListAsync();
            Assert.Contains(payorNames, name => string.Equals(name, "NC MEDICARE", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(payorNames, name => name is not null && name.Contains("MEDICAID", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(payorNames, name => string.Equals(name, "MEDICARE", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(payorNames, name => string.Equals(name, "MEDICAID", StringComparison.OrdinalIgnoreCase));

            var diagnoses = await context.EncounterDiagnoses
                .Where(ed => ed.EncounterId != null && ed.DiagnosisId != null && encounterIds.Contains(ed.EncounterId.Value))
                .Join(context.Diagnoses, ed => ed.DiagnosisId!.Value, d => d.Id, (_, d) => new { d.Icd10Code, d.EffectiveUntilDate })
                .ToListAsync();
            Assert.NotEmpty(diagnoses);
            Assert.All(diagnoses, diagnosis =>
            {
                Assert.Contains(diagnosis.Icd10Code!, char.IsLetter);
                Assert.True(diagnosis.EffectiveUntilDate is null || diagnosis.EffectiveUntilDate.Value.Date >= new DateTime(2026, 6, 26));
            });

            var chargeIds = await context.EncounterTransactionChargeAttributes
                .Where(attribute => attribute.EncounterTransactionId != null
                    && context.EncounterTransactions.Any(transaction =>
                        transaction.Id == attribute.EncounterTransactionId
                        && transaction.EncounterId != null
                        && encounterIds.Contains(transaction.EncounterId.Value)))
                .Select(attribute => attribute.ChargeId)
                .Distinct()
                .ToListAsync();
            Assert.NotEmpty(chargeIds);
            Assert.False(await context.Charges
                .Where(charge => chargeIds.Contains(charge.Id))
                .AnyAsync(charge => charge.HcpcsCodeId == 0 || charge.ChargeTypeId == 0));

            Assert.False(await context.Encounters
                .Where(e => encounterIds.Contains(e.Id))
                .AnyAsync(e => e.TrackId != null && !context.Tracks.Any(t => t.Id == e.TrackId)));
            Assert.False(await context.Encounters
                .Where(e => encounterIds.Contains(e.Id) && e.PrimaryPayorId != null)
                .Join(context.Payors, e => e.PrimaryPayorId!.Value, p => p.Id, (e, p) => new { Encounter = e, Payor = p })
                .AnyAsync(x => x.Payor.PrimaryProfessionalTrackId != null && x.Encounter.TrackId != x.Payor.PrimaryProfessionalTrackId));
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    [Fact]
    public async Task RealisticPopulationScenario_WithReferenceData_TraumaUsesTraumaDiagnosisFamily()
    {
        await RunScenario("realistic-population", SeedRunMode.Upsert, new Dictionary<string, object?>
        {
            ["encounterCount"] = 5,
            ["mixStrategy"] = "TraumaFocus",
            ["referenceDataProfile"] = "local-default",
            ["geographicDistribution"] = true
        });

        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            var diagnosisCodes = await context.Encounters
                .Where(e => e.LegacyAccountId != null && e.LegacyAccountId.StartsWith("SEED-RP-v1-"))
                .Join(context.EncounterDiagnoses, e => e.Id, ed => ed.EncounterId!.Value, (_, ed) => ed)
                .Where(ed => ed.DiagnosisId != null)
                .Join(context.Diagnoses, ed => ed.DiagnosisId!.Value, d => d.Id, (_, d) => d.Icd10Code)
                .ToListAsync();

            Assert.Contains(diagnosisCodes, code =>
                code is not null
                && (code.StartsWith("S", StringComparison.OrdinalIgnoreCase)
                    || code.StartsWith("T07", StringComparison.OrdinalIgnoreCase)));
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    [Fact]
    public async Task RealisticPopulationScenario_WithReferenceData_AgeDistributionWithinTolerance()
    {
        const int fakerSeed = 97531;
        await RunScenario("realistic-population", SeedRunMode.Upsert, new Dictionary<string, object?>
        {
            ["encounterCount"] = 50,
            ["referenceDataProfile"] = "local-default",
            ["geographicDistribution"] = true
        }, fakerSeed);

        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            var birthDates = await context.Encounters
                .Where(e => e.LegacyAccountId != null && e.LegacyAccountId.StartsWith("SEED-RP-v1-") && e.PatientId != null)
                .Join(context.Patients, e => e.PatientId!.Value, p => p.Id, (_, p) => p.BirthDate)
                .ToListAsync();

            Assert.Equal(50, birthDates.Count);
            var today = DateTime.Today;
            var ages = birthDates.Select(birthDate => birthDate.HasValue ? today.Year - birthDate.Value.Year : 0).ToList();
            var geriatricPercent = ages.Count(age => age >= 65) * 100 / ages.Count;
            var adultPercent = ages.Count(age => age is >= 18 and < 65) * 100 / ages.Count;
            var pediatricPercent = ages.Count(age => age is >= 1 and < 18) * 100 / ages.Count;
            var infantPercent = ages.Count(age => age < 1) * 100 / ages.Count;

            Assert.Equal(20, geriatricPercent);
            Assert.Equal(60, adultPercent);
            Assert.Equal(16, pediatricPercent);
            Assert.Equal(4, infantPercent);
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    [Fact]
    public async Task RealisticPopulationScenario_WithoutReferenceData_UsesPlannedAgeDistribution()
    {
        const int fakerSeed = 86421;
        await RunScenario("realistic-population", SeedRunMode.Upsert, new Dictionary<string, object?>
        {
            ["encounterCount"] = 50
        }, fakerSeed);

        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            var birthDates = await context.Encounters
                .Where(e => e.LegacyAccountId != null && e.LegacyAccountId.StartsWith("SEED-RP-v1-") && e.PatientId != null)
                .Join(context.Patients, e => e.PatientId!.Value, p => p.Id, (_, p) => p.BirthDate)
                .ToListAsync();

            Assert.Equal(50, birthDates.Count);
            var today = DateTime.Today;
            var ages = birthDates.Select(birthDate => birthDate.HasValue ? today.Year - birthDate.Value.Year : 0).ToList();
            Assert.Equal(10, ages.Count(age => age >= 65));
            Assert.Equal(30, ages.Count(age => age is >= 18 and < 65));
            Assert.Equal(8, ages.Count(age => age is >= 1 and < 18));
            Assert.Equal(2, ages.Count(age => age < 1));
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    [Fact]
    public async Task RealisticPopulationScenario_WithReferenceData_IsIdempotent()
    {
        var parameters = new Dictionary<string, object?>
        {
            ["encounterCount"] = 12,
            ["referenceDataProfile"] = "local-default",
            ["geographicDistribution"] = true
        };

        var firstReport = await RunScenario("realistic-population", SeedRunMode.Upsert, parameters);
        var firstEncounterCount = await CountEncounters("SEED-RP-v1-");
        var firstPatientCount = await CountPatientsForEncounters("SEED-RP-v1-");

        var secondReport = await RunScenario("realistic-population", SeedRunMode.Upsert, parameters);

        Assert.Equal(12, firstReport.Metrics["EncountersRequested"]);
        Assert.Equal(12, firstReport.Metrics["EncountersCreated"]);
        Assert.Equal(0, firstReport.Metrics["EncountersReused"]);
        Assert.Equal(12, secondReport.Metrics["EncountersRequested"]);
        Assert.Equal(0, secondReport.Metrics["EncountersCreated"]);
        Assert.Equal(12, secondReport.Metrics["EncountersReused"]);
        Assert.Equal(firstEncounterCount, await CountEncounters("SEED-RP-v1-"));
        Assert.Equal(firstPatientCount, await CountPatientsForEncounters("SEED-RP-v1-"));
    }

    [Fact]
    public async Task RealisticPopulationScenario_ChangedShapingParametersUseDifferentPersistedIdentity()
    {
        await RunScenario("realistic-population", SeedRunMode.Upsert, new Dictionary<string, object?>
        {
            ["encounterCount"] = 2,
            ["mixStrategy"] = "AllRoutine",
            ["referenceDataProfile"] = "local-default",
            ["geographicDistribution"] = true
        });

        var changedReport = await RunScenario("realistic-population", SeedRunMode.Upsert, new Dictionary<string, object?>
        {
            ["encounterCount"] = 2,
            ["mixStrategy"] = "AllEmergency",
            ["referenceDataProfile"] = "local-default",
            ["geographicDistribution"] = true
        });

        Assert.Equal(4, await CountEncounters("SEED-RP-v1-"));
        Assert.Equal(2, changedReport.Metrics["EncountersCreated"]);
        Assert.Equal(0, changedReport.Metrics["EncountersReused"]);
    }

    [Fact]
    public async Task Upsert_DoesNotAdoptEncounterOwnedByAnotherLegacySystem()
    {
        const int fakerSeed = 731992;
        var parameters = new Dictionary<string, object?> { ["encounterCount"] = 1 };
        await RunScenario("credit-posting", SeedRunMode.Upsert, parameters, fakerSeed);

        var seedIdentity = EncounterNumberGenerator.NormalizeSeedIdentity($"SEED-CP-{fakerSeed}-001");
        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            var collidingEncounter = await context.Encounters
                .SingleAsync(e => e.LegacySystem == EncounterNumberGenerator.SeedLegacySystem
                    && e.LegacyAccountId == seedIdentity);
            collidingEncounter.LegacySystem = "External.Import";
            collidingEncounter.EncounterNumber = EncounterNumberGenerator.Create(
                DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Unspecified),
                seedIdentity + "-external");
            await context.SaveChangesAsync();
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }

        var report = await RunScenario("credit-posting", SeedRunMode.Upsert, parameters, fakerSeed);

        var (verificationProvider, verificationContext) = DbContextFactory.Create(ConnectionString);
        try
        {
            Assert.Equal(2, await verificationContext.Encounters.CountAsync(e => e.LegacyAccountId == seedIdentity));
            Assert.Equal(1, await verificationContext.Encounters.CountAsync(
                e => e.LegacySystem == EncounterNumberGenerator.SeedLegacySystem
                    && e.LegacyAccountId == seedIdentity));
            Assert.Equal(1, report.Metrics["EncountersCreated"]);
            Assert.Equal(0, report.Metrics["EncountersReused"]);
        }
        finally
        {
            await verificationContext.DisposeAsync();
            await verificationProvider.DisposeAsync();
        }
    }

    [Fact]
    public async Task ReusedBuilderContext_ResetDoesNotReturnDeletedCachedEncounters()
    {
        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            var builderContext = new BuilderContext(context, seed: 11223);
            var runner = new SeedScenarioRunner(new SeedScenarioRegistry(builderContext));
            var parameters = new Dictionary<string, object?> { ["encounterCount"] = 2 };

            var upsert = new SeedRunContext(builderContext, 11223, "EMS|MC", SeedRunMode.Upsert, "first", parameters);
            await runner.RunAsync("credit-posting", upsert);
            var reset = new SeedRunContext(
                builderContext, 11223, "EMS|MC", SeedRunMode.ResetScenario, "reset", parameters,
                allowDestructiveOperations: true);
            var resetReport = await runner.RunAsync("credit-posting", reset);

            Assert.Equal(2, await context.Encounters.CountAsync(e => e.LegacyAccountId != null && e.LegacyAccountId.StartsWith("SEED-CP-")));
            Assert.Equal(2, resetReport.Metrics["EncountersCreated"]);
            Assert.Equal(0, resetReport.Metrics["EncountersReused"]);
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    [Fact]
    public async Task MvpScenarios_RunIdempotently_AndResetScenarioOwnedData()
    {
        var cases = new[]
        {
            new ScenarioCase("billing-rules", "SEED-BR-", 3, new Dictionary<string, object?>
            {
                ["postApprovalCount"] = 1,
                ["postCreationCount"] = 1,
                ["postEligibilityCount"] = 1
            }),
            new ScenarioCase("post-track-change-rule", "SEED-PTC-", 3, new Dictionary<string, object?>
            {
                ["encounterCount"] = 1,
                ["referenceDataProfile"] = "local-default"
            }),
            new ScenarioCase("payor-state", "SEED-MPS-", 1, new Dictionary<string, object?>
            {
                ["encounterCount"] = 1
            }),
            new ScenarioCase("credit-posting", "SEED-CP-", 1, new Dictionary<string, object?>
            {
                ["encounterCount"] = 1
            }),
            new ScenarioCase("encounter-advancement", "SEED-EA-", 1, new Dictionary<string, object?>
            {
                ["encounterCount"] = 1
            }),
            new ScenarioCase("air-transport-narrative-rule", "SEED-ATR-", 2, new Dictionary<string, object?>()),
            new ScenarioCase("realistic-population", "SEED-RP-", 2, new Dictionary<string, object?>
            {
                ["encounterCount"] = 2,
                ["referenceDataProfile"] = "local-default",
                ["geographicDistribution"] = true
            })
        };

        foreach (var scenarioCase in cases)
        {
            var firstReport = await RunScenario(scenarioCase.Name, SeedRunMode.Upsert, scenarioCase.Parameters);
            Assert.Equal(scenarioCase.ExpectedCountAfterRun, await CountEncounters(scenarioCase.SeedIdentityPrefix));
            Assert.Equal(scenarioCase.ExpectedCountAfterRun, firstReport.Metrics["EncountersRequested"]);
            Assert.Equal(scenarioCase.ExpectedCountAfterRun, firstReport.Metrics["EncountersCreated"]);
            Assert.Equal(0, firstReport.Metrics["EncountersReused"]);
            Assert.True(await AllEncounterNumbersUseCanonicalFormat());
            Assert.True(await AllChargeAttributesBelongToChargeTransactions(scenarioCase.SeedIdentityPrefix));

            var repeatedReport = await RunScenario(scenarioCase.Name, SeedRunMode.Upsert, scenarioCase.Parameters);
            Assert.Equal(scenarioCase.ExpectedCountAfterRun, await CountEncounters(scenarioCase.SeedIdentityPrefix));
            Assert.Equal(scenarioCase.ExpectedCountAfterRun, repeatedReport.Metrics["EncountersRequested"]);
            Assert.Equal(0, repeatedReport.Metrics["EncountersCreated"]);
            Assert.Equal(scenarioCase.ExpectedCountAfterRun, repeatedReport.Metrics["EncountersReused"]);

            await RunScenario(scenarioCase.Name, SeedRunMode.Append, scenarioCase.Parameters);
            Assert.True(await CountEncounters(scenarioCase.SeedIdentityPrefix) > scenarioCase.ExpectedCountAfterRun);

            if (scenarioCase.Name == "realistic-population")
            {
                await AddPatientLockForSeededEncounter(scenarioCase.SeedIdentityPrefix);
            }

            await RunScenario(scenarioCase.Name, SeedRunMode.ResetScenario, scenarioCase.Parameters);
            Assert.Equal(scenarioCase.ExpectedCountAfterRun, await CountEncounters(scenarioCase.SeedIdentityPrefix));
        }
    }

    [Fact]
    public async Task AirTransportNarrativeRuleScenario_SeedsCompleteAndMissingCoordinates()
    {
        await RunScenario(
            "air-transport-narrative-rule",
            SeedRunMode.ResetScenario,
            new Dictionary<string, object?>());

        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            var encounters = await context.Encounters
                .AsNoTracking()
                .Include(candidate => candidate.PrimaryPayor)
                .Include(candidate => candidate.Provider)
                .Include(candidate => candidate.Track)!
                    .ThenInclude(track => track!.TrackStepConfigurations)
                .Include(candidate => candidate.EncounterTransactions)!
                    .ThenInclude(transaction => transaction.EncounterTransactionChargeAttributes)
                .Where(candidate => candidate.LegacyAccountId != null
                    && candidate.LegacyAccountId.StartsWith("SEED-ATR-"))
                .OrderBy(candidate => candidate.LegacyAccountId)
                .ToListAsync();

            Assert.Equal(2, encounters.Count);
            Assert.True(await context.EncounterNoteCategories.AnyAsync(
                category => category.Name == "Billing Rules - LCD/PBV"));
            Assert.All(encounters, encounter =>
            {
                Assert.Equal(EncounterStatus.Pending, encounter.Status);
                Assert.Null(encounter.LegacySystem); // Native approval must route through BillingRulesEnqueuer.
                Assert.Equal("CA MEDICAID - MEDI-CAL", encounter.PrimaryPayor!.InternalName);
                Assert.True(encounter.Provider!.IsCapturingGpsCoordinates);
                Assert.True(encounter.Provider.IsAcceptingMileageOnlyCharges);
                Assert.NotNull(encounter.OriginLocationId);
                Assert.NotNull(encounter.DestinationLocationId);
                Assert.Equal("95814-1234", encounter.OriginZipCode);
                Assert.Equal("95814-1234", encounter.DestinationZipCode);
                Assert.Equal(SignatureType.Release_Assign, encounter.SignatureType);
                Assert.Equal(TransportReason.A, encounter.TransportReason);
                Assert.NotNull(encounter.StepId);
                Assert.Contains(encounter.Track!.TrackStepConfigurations!, step => step.StepId == encounter.StepId);

                var transaction = Assert.Single(encounter.EncounterTransactions!);
                Assert.Equal(EncounterTransactionType.Charge, transaction.Type);
                Assert.Equal(EncounterTransactionStatus.Posted, transaction.Status);
                Assert.False(transaction.IsReversed);
                Assert.Equal(10000, transaction.BalanceAmount);
                Assert.Equal(10000, Assert.Single(transaction.EncounterTransactionChargeAttributes!).UnitPrice);
                Assert.Equal("A0435", Assert.Single(transaction.EncounterTransactionChargeAttributes!).Hcpcs);
            });

            var complete = encounters[0];
            Assert.Equal(38.57125m, complete.OriginLatitude);
            Assert.Equal(-121.49695m, complete.OriginLongitude);
            Assert.Equal(38.55356667m, complete.DestinationLatitude);
            Assert.Equal(-121.44271667m, complete.DestinationLongitude);

            var missing = encounters[1];
            Assert.Null(missing.OriginLatitude);
            Assert.Null(missing.OriginLongitude);
            Assert.Null(missing.DestinationLatitude);
            Assert.Null(missing.DestinationLongitude);
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    private async Task<SeedRunReport> RunScenario(
        string scenarioName,
        SeedRunMode mode,
        IReadOnlyDictionary<string, object?> parameters,
        int fakerSeed = 24680)
    {
        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            var builderContext = new BuilderContext(context, seed: fakerSeed);
            var registry = new SeedScenarioRegistry(builderContext);
            var runner = new SeedScenarioRunner(registry);
            var runContext = new SeedRunContext(
                builderContext,
                fakerSeed: fakerSeed,
                tenant: "EMS|MC",
                mode: mode,
                runKey: Guid.NewGuid().ToString("N"),
                parameters: parameters,
                allowDestructiveOperations: mode == SeedRunMode.ResetScenario);

            var report = await runner.RunAsync(scenarioName, runContext);

            Assert.True(report.Succeeded, report.ErrorMessage);
            return report;
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    private async Task<int> CountEncounters(string encounterNumberPrefix)
    {
        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            return await context.Encounters.CountAsync(e =>
                e.LegacyAccountId != null && e.LegacyAccountId.StartsWith(encounterNumberPrefix));
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    private async Task<int> CountPatientsForEncounters(string encounterNumberPrefix)
    {
        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            return await context.Encounters
                .Where(e => e.LegacyAccountId != null && e.LegacyAccountId.StartsWith(encounterNumberPrefix))
                .Select(e => e.PatientId)
                .Distinct()
                .CountAsync();
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    private async Task AddPatientLockForSeededEncounter(string seedIdentityPrefix)
    {
        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            var patientId = await context.Encounters
                .Where(encounter => encounter.LegacyAccountId != null
                    && encounter.LegacyAccountId.StartsWith(seedIdentityPrefix))
                .Select(encounter => encounter.PatientId)
                .FirstAsync();

            context.PatientLocks.Add(new PatientLock
            {
                PatientId = patientId,
                UserName = "Seeder integration test",
                UserId = 1,
                LockedUntilTimestamp = DateTime.SpecifyKind(DateTime.UtcNow.AddMinutes(5), DateTimeKind.Unspecified)
            });
            await context.SaveChangesAsync();
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    private async Task<bool> AllEncounterNumbersUseCanonicalFormat()
    {
        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            var encounterNumbers = await context.Encounters
                .Select(e => e.EncounterNumber)
                .ToListAsync();

            return encounterNumbers.All(number =>
                number is not null && EncounterNumberGenerator.IsValid(number));
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    private async Task<bool> AllChargeAttributesBelongToChargeTransactions(string seedIdentityPrefix)
    {
        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            return !await context.EncounterTransactionChargeAttributes
                .AnyAsync(attribute =>
                    attribute.EncounterTransaction!.Encounter!.LegacyAccountId != null
                    && attribute.EncounterTransaction.Encounter.LegacyAccountId.StartsWith(seedIdentityPrefix)
                    && attribute.EncounterTransaction.Type != EncounterTransactionType.Charge);
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    private async Task<ReferenceDataCounts> ImportReferenceDataAndGetCounts()
    {
        var (provider, context) = DbContextFactory.Create(ConnectionString);
        try
        {
            var builderContext = new BuilderContext(context, seed: 13579);
            var runContext = new SeedRunContext(
                builderContext,
                fakerSeed: 13579,
                tenant: "EMS|MC",
                mode: SeedRunMode.Upsert,
                runKey: "reference-data-test",
                parameters: new Dictionary<string, object?>
                {
                    ["referenceDataProfile"] = "local-default"
                });

            await BasicDataHelper.EnsureAsync(runContext);

            Assert.Contains(builderContext.GetCreated<Payor>(), p => p.InternalName == "BILL PATIENT");
            Assert.Contains(runContext.Warnings, warning => warning.Contains("payor_modifier_override", StringComparison.OrdinalIgnoreCase));

            return new ReferenceDataCounts(
                await context.Payors.CountAsync(),
                await context.Charges.CountAsync(),
                await context.Diagnoses.CountAsync(),
                await context.Tracks.CountAsync(),
                await context.TrackStepConfigurations.CountAsync(),
                runContext.Warnings.Count);
        }
        finally
        {
            await context.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    private sealed record ReferenceDataCounts(
        int Payors,
        int Charges,
        int Diagnoses,
        int Tracks,
        int TrackStepConfigurations,
        int WarningCount);

    private sealed record ScenarioCase(
        string Name,
        string SeedIdentityPrefix,
        int ExpectedCountAfterRun,
        IReadOnlyDictionary<string, object?> Parameters);
}
