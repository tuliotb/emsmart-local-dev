using System.Text.RegularExpressions;
using EMSmart.Seeder.Infrastructure;
using EMSmart.Seeder.Model;
using EMSmart.Seeder.Reporting;
using EMSmart.Seeder.Specs;
using EMSmartApi.Domain.Entities;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;

namespace EMSmart.Seeder.IntegrationTests;

[Collection("Postgres")]
public sealed class SpecRunnerTests(PostgresFixture postgres)
{
    private const string FullSpec = """
        {
          "key": "runner-full",
          "provider": { "name": "Runner Test EMS", "state": "FL", "properties": { "isAcceptingMileageOnlyCharges": true } },
          "encounters": [{
            "key": "a",
            "status": "Approved",
            "levelOfService": "ALS",
            "dateOfService": "2026-01-05",
            "mileage": 12.7,
            "chiefComplaint": "Chest pain",
            "patient": { "firstName": "Ada", "lastName": "Lovelace", "age": 70, "gender": "Female", "state": "FL" },
            "payors": [
              { "alias": "Medicare" },
              { "name": "RUNNER WHOLE MILES", "alias": "Commercial", "properties": { "isFractionalMileageAccepted": false } }
            ],
            "diagnoses": ["R07.9", "Custom chest discomfort"],
            "notes": [{ "body": "Pinned billing note", "category": "Billing", "isPinned": true }],
            "tags": ["fixture"],
            "charges": [
              { "key": "base", "hcpcs": "A0427", "unitPrice": 650.00 },
              { "key": "miles", "hcpcs": "A0425", "quantity": 12.7, "unitPrice": 12.50, "status": "Pending" }
            ],
            "credits": [
              { "amount": 400.00, "type": "Payment", "chargeKey": "base" },
              { "amount": 50.00, "type": "Manual_Contractual_Allowance", "chargeKey": "base", "denialCodes": ["CO45", "co97"],
                "payor": { "name": "RUNNER WHOLE MILES" } }
            ]
          }],
          "entities": [{ "type": "EncounterTag", "linkTo": "a", "values": { "key": "generic", "value": "yes" } }]
        }
        """;

    [Fact]
    public async Task NewProvidersGetEveryBillingRuleTriggerEnabledUnlessTheFixtureConfiguresIt()
    {
        const string spec = """
            {
              "key": "runner-br-triggers",
              "provider": { "name": "Runner Trigger EMS" },
              "encounters": [{ "key": "a" }],
              "entities": [{ "type": "ProviderBillingRuleConfiguration", "linkTo": "provider", "values": { "RuleType": "Post_Approval", "IsEnabled": false } }]
            }
            """;

        var report = await postgres.RunAsync(spec);

        Assert.True(report.Succeeded, report.Error?.ToString());
        await postgres.QueryAsync(async db =>
        {
            var providerId = await db.Providers.Where(row => row.DisplayName == "Runner Trigger EMS").Select(row => row.Id).SingleAsync();
            var configured = await db.ProviderBillingRuleConfigurations.Where(row => row.ProviderId == providerId)
                .ToDictionaryAsync(row => row.RuleType, row => row.IsEnabled);
            Assert.Equal(Enum.GetValues<EncounterBillingRuleType>().Order(), configured.Keys.Order());
            Assert.False(configured[EncounterBillingRuleType.Post_Approval]);
            Assert.All(configured.Where(pair => pair.Key != EncounterBillingRuleType.Post_Approval), pair => Assert.True(pair.Value));
            return 0;
        });
    }

    [Fact]
    public async Task UpsertCreatesTheWholeEncounterGraphAndReusesItOnRerun()
    {
        var first = await postgres.RunAsync(FullSpec);

        Assert.True(first.Succeeded, first.Error?.ToString());
        Assert.True(first.Persisted);
        Assert.Equal(1, first.Inserted);
        Assert.Equal(1, first.Metrics["EncountersCreated"]);
        var seeded = Assert.Single(first.Entities.Encounters);
        Assert.Equal("a", seeded.Key);
        Assert.Equal("SEED-SPEC-runner-full:a", seeded.LegacyAccountId);
        Assert.Equal($"http://127.0.0.1:5001/v1/encounters/{seeded.Id}", seeded.Urls!.Encounter);
        Assert.Equal("ALS", seeded.LevelOfService);
        Assert.Equal(1, seeded.NotesCount);
        Assert.Contains("Encounter", first.Entities.CreatedIds!.Keys);

        await postgres.QueryAsync(async db =>
        {
            var encounter = await db.Encounters.Include(row => row.Provider).Include(row => row.PrimaryPayor)
                .SingleAsync(row => row.LegacyAccountId == "SEED-SPEC-runner-full:a");
            // E2 skips Billing Rules for any legacy system other than EMSmart1, so seeded encounters leave it null.
            Assert.Null(encounter.LegacySystem);
            Assert.True(await db.EncounterNoteCategories.AnyAsync(row => row.Name == "Eligibility Verification"));
            Assert.Equal(EncounterStatus.Approved, encounter.Status);
            Assert.NotNull(encounter.ApprovedDateTime);
            Assert.Equal(DateTimeKind.Unspecified, encounter.CreateTimestamp!.Value.Kind);
            Assert.Matches(new Regex(@"^\d{2}-E\d{6}$"), encounter.EncounterNumber!);
            Assert.Equal(12.7m, encounter.LoadedMileage);
            Assert.True(encounter.Provider!.IsAcceptingMileageOnlyCharges);
            Assert.Equal(UsStateCode.FL, encounter.Provider.PhysicalState);
            Assert.Matches(new Regex(@"^\d{10}$"), encounter.Provider.Npi!);
            Assert.Equal("MEDICARE", encounter.PrimaryPayor!.InternalName);

            var payors = await db.EncounterPayors.Where(row => row.EncounterId == encounter.Id).OrderBy(row => row.Order)
                .Select(row => new { row.Order, row.Payor!.InternalName, row.Payor.IsFractionalMileageAccepted }).ToListAsync();
            Assert.Equal([1, 2], payors.Select(row => row.Order!.Value));
            Assert.Equal("RUNNER WHOLE MILES", payors[1].InternalName);
            Assert.False(payors[1].IsFractionalMileageAccepted);

            var transactions = await db.EncounterTransactions.Where(row => row.EncounterId == encounter.Id).OrderBy(row => row.Sequence).ToListAsync();
            Assert.Equal([EncounterTransactionType.Charge, EncounterTransactionType.Charge, EncounterTransactionType.Credit, EncounterTransactionType.Credit],
                transactions.Select(row => row.Type!.Value));
            Assert.All(transactions, row => Assert.Equal(EncounterTransactionCategory.Manual, row.Category));
            Assert.Equal(EncounterTransactionStatus.Pending, transactions[1].Status);
            // Like E2, every transaction stores its own amount; the ledger derives the running balance.
            Assert.Equal([65000, 15875, 40000, 5000], transactions.Select(row => row.BalanceAmount!.Value));
            Assert.All(await db.EncounterTransactionCreditGroups
                    .Where(row => row.EncounterTransactionCreditAttributes!.Any(attribute => attribute.EncounterTransaction!.EncounterId == encounter.Id))
                    .ToListAsync(),
                group => Assert.Equal(EncounterCreditPostingSource.Manual, group.PostingSource));

            // The fields E2's EncounterApprovedValidator requires for PUT /v1/encounters.
            Assert.NotNull(encounter.OriginLocationId);
            Assert.NotNull(encounter.DestinationLocationId);
            Assert.All(new[] { encounter.OriginAddress1, encounter.OriginCity, encounter.OriginZipCode,
                encounter.DestinationAddress1, encounter.DestinationCity, encounter.DestinationZipCode },
                value => Assert.False(string.IsNullOrEmpty(value)));
            Assert.Equal(UsStateCode.FL, encounter.OriginState);
            Assert.NotNull(encounter.DestinationState);
            Assert.Equal(TransportReason.A, encounter.TransportReason);
            Assert.True(encounter.IsAssignmentAccepted);
            Assert.NotNull(encounter.TrackId);
            Assert.NotNull(encounter.StepId);
            var patient = await db.Patients.SingleAsync(row => row.Id == encounter.PatientId);
            Assert.Equal(ResponsiblePartyRelationship.Self, patient.ResponsiblePartyRelationship);
            Assert.Equal((patient.FirstName, patient.LastName, patient.BirthDate, patient.SSN, patient.Gender),
                (patient.ResponsiblePartyFirstName, patient.ResponsiblePartyLastName, patient.ResponsiblePartyBirthDate,
                    patient.ResponsiblePartySSN, patient.ResponsiblePartyGender));
            Assert.Equal((patient.ResidenceAddress1, patient.ResidenceCity, patient.ResidenceState, patient.ResidenceZipCode),
                (patient.ResponsiblePartyAddress1, patient.ResponsiblePartyCity, patient.ResponsiblePartyState, patient.ResponsiblePartyZipCode));
            Assert.Equal(patient.ResidencePhoneNumber, patient.ResponsiblePartyPhoneNumber);

            var mileage = await db.EncounterTransactionChargeAttributes.SingleAsync(row => row.EncounterTransactionId == transactions[1].Id);
            Assert.Equal(12.7m, mileage.Quantity);
            Assert.Equal(1250, mileage.UnitPrice);
            Assert.Equal(ChargeSystemCode.Mileage, (await db.Charges.SingleAsync(row => row.Id == mileage.ChargeId)).SystemCode);

            var allowance = await db.Set<EncounterTransactionCreditAttribute>().Include(row => row.Payor)
                .SingleAsync(row => row.EncounterTransactionId == transactions[3].Id);
            Assert.Equal(transactions[0].Id, allowance.ChargeEncounterTransactionId);
            Assert.NotNull(allowance.EncounterTransactionServiceLineId);
            Assert.Equal("RUNNER WHOLE MILES", allowance.Payor!.InternalName);
            var codes = await db.Set<EncounterTransactionCreditAttributeDenialCode>()
                .Where(row => row.EncounterTransactionCreditAttributeId == allowance.Id).Select(row => row.DenialCode!.Code).OrderBy(code => code).ToListAsync();
            Assert.Equal(["CO45", "CO97"], codes);

            var tags = await db.Set<EncounterTag>().Where(row => row.EncounterId == encounter.Id).Select(row => row.Key).ToListAsync();
            Assert.Contains("fixture", tags);
            Assert.Contains("generic", tags);
            Assert.Contains(tags, tag => tag.StartsWith(SpecValidator.PinTagPrefix));
            Assert.Equal(2, await db.EncounterDiagnoses.CountAsync(row => row.EncounterId == encounter.Id));
            var custom = await db.Diagnoses.SingleAsync(row => row.Description == "Custom chest discomfort");
            Assert.Equal(new DateTime(2020, 1, 1), custom.EffectiveOnDate);
            Assert.Equal(new DateTime(2099, 12, 31), custom.EffectiveUntilDate);
            Assert.Equal("Chest pain", (await db.Set<EncounterNarrative>().SingleAsync(row => row.EncounterId == encounter.Id)).Narrative);
            return 0;
        });

        var before = await CountRowsAsync();
        var second = await postgres.RunAsync(FullSpec);

        Assert.True(second.Succeeded, second.Error?.ToString());
        Assert.Equal(0, second.Inserted);
        Assert.Equal(1, second.Reused);
        Assert.Equal(1, second.Metrics["EncountersReused"]);
        Assert.Equal(before, await CountRowsAsync());
    }

    [Fact]
    public async Task ReuseAndResetStillFindEncountersFromOlderSeederVersions()
    {
        const string spec = """{"key":"runner-former","encounters":[{"status":"New"}]}""";
        Assert.True((await postgres.RunAsync(spec)).Succeeded);
        await MarkAsFormerSeederEncounterAsync("SEED-SPEC-runner-former");

        var rerun = await postgres.RunAsync(spec);
        Assert.True(rerun.Succeeded, rerun.Error?.ToString());
        Assert.Equal(1, rerun.Reused);
        Assert.Null(await postgres.QueryAsync(db => db.Encounters.Where(row => row.LegacyAccountId == "SEED-SPEC-runner-former")
            .Select(row => row.LegacySystem).SingleAsync()));

        await MarkAsFormerSeederEncounterAsync("SEED-SPEC-runner-former");
        var formerId = Assert.Single(await OwnedEncounterIdsAsync("SEED-SPEC-runner-former"));
        var reset = await postgres.RunAsync(spec, SeedRunMode.ResetScenario);
        Assert.True(reset.Succeeded, reset.Error?.ToString());
        Assert.NotEqual(formerId, Assert.Single(await OwnedEncounterIdsAsync("SEED-SPEC-runner-former")));
    }

    [Fact]
    public async Task AppendAddsACopyAndResetScenarioRemovesEveryOwnedCopy()
    {
        const string spec = """{"key":"runner-reset","encounters":[{"status":"New"},{"key":"b","patient":{"firstName":"Bo"}}]}""";
        Assert.True((await postgres.RunAsync(spec)).Succeeded);
        var originalIds = await OwnedEncounterIdsAsync("SEED-SPEC-runner-reset");

        var appended = await postgres.RunAsync(spec, SeedRunMode.Append);
        Assert.True(appended.Succeeded, appended.Error?.ToString());
        Assert.Equal(2, appended.Inserted);
        Assert.Equal(4, (await OwnedEncounterIdsAsync("SEED-SPEC-runner-reset")).Length);

        var reset = await postgres.RunAsync(spec, SeedRunMode.ResetScenario);
        Assert.True(reset.Succeeded, reset.Error?.ToString());
        var resetIds = await OwnedEncounterIdsAsync("SEED-SPEC-runner-reset");
        Assert.Equal(2, resetIds.Length);
        Assert.Empty(resetIds.Intersect(originalIds));
        Assert.Equal(0, await postgres.QueryAsync(db => db.Patients.CountAsync(row => row.FirstName == "Bo" && !db.Encounters.Any(e => e.PatientId == row.Id))));
    }

    [Fact]
    public async Task DryRunReportsTheInsertsAndRollsBack()
    {
        var report = await postgres.RunAsync("""{"key":"runner-dry","encounters":[{"charges":[{"hcpcs":"A0429"}]}]}""", dryRun: true);

        Assert.True(report.Succeeded, report.Error?.ToString());
        Assert.True(report.DryRun);
        Assert.True(report.RolledBack);
        Assert.False(report.Persisted);
        Assert.Equal(1, report.Created["Encounter"]);
        Assert.Equal(report.Created, report.EntityCounts);
        Assert.Empty(await OwnedEncounterIdsAsync("SEED-SPEC-runner-dry"));
    }

    [Fact]
    public async Task AFailureRollsBackEveryRowOfTheRun()
    {
        var report = await postgres.RunAsync("""{"key":"runner-fail","encounters":[{"key":"ok"},{"key":"bad","levelOfService":"Teleport"}]}""");

        Assert.False(report.Succeeded);
        Assert.True(report.RolledBack);
        Assert.Equal("levelOfService", report.Error!.Property);
        Assert.Empty(await OwnedEncounterIdsAsync("SEED-SPEC-runner-fail"));
    }

    [Fact]
    public async Task ProviderAndPayorPropertiesUpdateRowsThatAlreadyExist()
    {
        await postgres.RunAsync("""{"key":"runner-props","provider":{"name":"Props EMS","properties":{"isTest":false}},"payor":{"name":"PROPS PLAN","properties":{"isFractionalMileageAccepted":true}}}""");
        var report = await postgres.RunAsync("""{"key":"runner-props","provider":{"name":"Props EMS","properties":{"isTest":true}},"payor":{"name":"PROPS PLAN","properties":{"isFractionalMileageAccepted":false}}}""");

        Assert.True(report.Succeeded, report.Error?.ToString());
        Assert.True(await postgres.QueryAsync(db => db.Providers.Where(row => row.LegalName == "Props EMS").Select(row => row.IsTest).SingleAsync()));
        Assert.False(await postgres.QueryAsync(db => db.Payors.Where(row => row.InternalName == "PROPS PLAN").Select(row => row.IsFractionalMileageAccepted).SingleAsync()));
    }

    [Fact]
    public async Task ConcurrentUpsertsOfOneSpecCreateItsEncountersOnce()
    {
        const string spec = """{"key":"runner-lock","encounters":[{},{"key":"b"},{"key":"c"}]}""";
        var reports = await Task.WhenAll(postgres.RunAsync(spec), postgres.RunAsync(spec));

        Assert.All(reports, report => Assert.True(report.Succeeded, report.Error?.ToString()));
        Assert.Equal(3, reports.Sum(report => report.Inserted));
        Assert.Equal(3, (await OwnedEncounterIdsAsync("SEED-SPEC-runner-lock")).Length);
    }

    [Fact]
    public async Task ReusedEncounterStillAppliesProviderAndPayorProperties()
    {
        static string Spec(bool flag) => $$"""
            {
              "key": "runner-reuse",
              "provider": { "name": "Reuse Props EMS", "properties": { "isAcceptingMileageOnlyCharges": {{(flag ? "true" : "false")}} } },
              "encounters": [{
                "key": "a",
                "payors": [
                  { "name": "REUSE PRIMARY PLAN", "alias": "Commercial", "properties": { "isFractionalMileageAccepted": {{(flag ? "true" : "false")}} } },
                  { "name": "REUSE SECOND PLAN", "alias": "Commercial", "properties": { "isPolicyNumberRequired": {{(flag ? "false" : "true")}} } }
                ]
              }]
            }
            """;
        var first = await postgres.RunAsync(Spec(true));
        Assert.True(first.Succeeded, first.Error?.ToString());
        Assert.Equal(1, first.Inserted);

        var second = await postgres.RunAsync(Spec(false));

        Assert.True(second.Succeeded, second.Error?.ToString());
        Assert.Equal(1, second.Reused);
        Assert.Equal(0, second.Inserted);
        Assert.False(await postgres.QueryAsync(db => db.Providers.Where(row => row.LegalName == "Reuse Props EMS")
            .Select(row => row.IsAcceptingMileageOnlyCharges).SingleAsync()));
        Assert.False(await postgres.QueryAsync(db => db.Payors.Where(row => row.InternalName == "REUSE PRIMARY PLAN")
            .Select(row => row.IsFractionalMileageAccepted).SingleAsync()));
        Assert.True(await postgres.QueryAsync(db => db.Payors.Where(row => row.InternalName == "REUSE SECOND PLAN")
            .Select(row => row.IsPolicyNumberRequired).SingleAsync()));
    }

    [Fact]
    public async Task ReusedEncounterMatchesPayorOverridesByIdentityAfterPayorReorder()
    {
        const string spec = """
            {
              "key": "rn-reord",
              "encounters": [{
                "key": "e1",
                "payors": [
                  { "name": "REORDER FRAC PLAN", "properties": { "IsFractionalMileageAccepted": true } },
                  { "name": "REORDER WHOLE PLAN", "properties": { "IsFractionalMileageAccepted": false } }
                ]
              }]
            }
            """;
        Assert.True((await postgres.RunAsync(spec)).Succeeded);

        // Simulate a live E2 save swapping primary/secondary payor order.
        await postgres.QueryAsync(async db =>
        {
            var links = await db.EncounterPayors
                .Where(row => row.Encounter!.LegacyAccountId == "SEED-SPEC-rn-reord:e1")
                .OrderBy(row => row.Order)
                .ToListAsync();
            links[0].Order = 2;
            links[1].Order = 1;
            return await db.SaveChangesAsync();
        });

        var rerun = await postgres.RunAsync(spec);
        Assert.True(rerun.Succeeded, rerun.Error?.ToString());
        Assert.Equal(1, rerun.Reused);
        Assert.True(await postgres.QueryAsync(db => db.Payors.Where(row => row.InternalName == "REORDER FRAC PLAN")
            .Select(row => row.IsFractionalMileageAccepted).SingleAsync()));
        Assert.False(await postgres.QueryAsync(db => db.Payors.Where(row => row.InternalName == "REORDER WHOLE PLAN")
            .Select(row => row.IsFractionalMileageAccepted).SingleAsync()));
    }

    [Fact]
    public async Task AppendReusesASharedGenericEntityAndCopiesEncounterLinkedOnes()
    {
        const string spec = """
            {
              "key": "rn-share",
              "encounters": [{ "key": "a" }],
              "entities": [
                { "type": "Location", "values": { "Name": "Append Shared Station", "IsEnabled": true } },
                { "type": "EPcrVendor", "values": { "Name": "Append Shared Vendor", "IsEnabled": true } },
                { "type": "EncounterTag", "linkTo": "a", "values": { "key": "append-generic", "value": "yes" } }
              ]
            }
            """;
        Assert.True((await postgres.RunAsync(spec)).Succeeded);

        var appended = await postgres.RunAsync(spec, SeedRunMode.Append);

        Assert.True(appended.Succeeded, appended.Error?.ToString());
        Assert.Equal(1, appended.Inserted);
        Assert.Equal(2, (await OwnedEncounterIdsAsync("SEED-SPEC-rn-share")).Length);
        Assert.Equal(1, await postgres.QueryAsync(db => db.Locations.CountAsync(row => row.Name == "Append Shared Station")));
        Assert.Equal(1, await postgres.QueryAsync(db => db.EPcrVendors.CountAsync(row => row.Name == "Append Shared Vendor")));
        Assert.Equal(2, await postgres.QueryAsync(db => db.Set<EncounterTag>().CountAsync(row => row.Key == "append-generic")));

        // Appending with extra attributes on the same Location name must reuse it instead of hitting uk_location__name.
        var appendedWithExtraCity = await postgres.RunAsync("""
            {
              "key": "rn-share",
              "encounters": [{ "key": "a" }],
              "entities": [
                { "type": "Location", "values": { "Name": "Append Shared Station", "IsEnabled": true, "PhysicalCity": "Durham" } }
              ]
            }
            """, SeedRunMode.Append);
        Assert.True(appendedWithExtraCity.Succeeded, appendedWithExtraCity.Error?.ToString());
        Assert.Equal(1, await postgres.QueryAsync(db => db.Locations.CountAsync(row => row.Name == "Append Shared Station")));
    }

    [Fact]
    public async Task ApprovedEncounterGetsTheFieldsE2RequiresToApprove()
    {
        var report = await postgres.RunAsync("""
            {"key":"runner-appr","encounters":[{"status":"Approved","levelOfService":"ALS","dateOfService":"2026-01-05",
              "patient":{"firstName":"Kid","age":10,"state":"NC"}}]}
            """);

        Assert.True(report.Succeeded, report.Error?.ToString());
        await postgres.QueryAsync(async db =>
        {
            var encounter = await db.Encounters.Include(row => row.Patient).SingleAsync(row => row.LegacyAccountId == "SEED-SPEC-runner-appr");
            Assert.Equal(5m, encounter.LoadedMileage);
            Assert.Equal(SignatureType.Release_Assign, encounter.SignatureType);
            var diagnosis = await db.EncounterDiagnoses.Where(row => row.EncounterId == encounter.Id).Select(row => row.Diagnosis!.Icd10Code).SingleAsync();
            Assert.Equal("R69", diagnosis);
            var charge = await db.EncounterTransactionChargeAttributes
                .SingleAsync(row => row.EncounterTransaction!.EncounterId == encounter.Id);
            Assert.Equal("A0427", charge.Hcpcs);
            Assert.Equal(EncounterTransactionStatus.Posted,
                (await db.EncounterTransactions.SingleAsync(row => row.Id == charge.EncounterTransactionId)).Status);
            // A minor cannot be their own responsible party in E2.
            Assert.Equal(ResponsiblePartyRelationship.Mother, encounter.Patient!.ResponsiblePartyRelationship);
            Assert.False(string.IsNullOrEmpty(encounter.Patient.ResponsiblePartyFirstName));
            Assert.Equal(encounter.Patient.ResidenceAddress1, encounter.Patient.ResponsiblePartyAddress1);
            return 0;
        });
    }

    [Fact]
    public async Task StepResolvesAmongTheSelectedTracksSteps()
    {
        var report = await postgres.RunAsync("""{"key":"runner-step","encounters":[{"track":"Review Pt Billing Track","step":"Billing"}]}""");
        Assert.True(report.Succeeded, report.Error?.ToString());
        Assert.Equal("Billing", await postgres.QueryAsync(db => db.Encounters
            .Where(row => row.LegacyAccountId == "SEED-SPEC-runner-step").Select(row => row.Step!.Name).SingleAsync()));

        var failed = await postgres.RunAsync("""{"key":"runner-step2","encounters":[{"track":"Review Pt Billing Track","step":"Coding"}]}""");

        Assert.False(failed.Succeeded);
        Assert.Equal("step", failed.Error!.Property);
        Assert.Contains("Review Pt Billing Track", failed.Error.Message);
        Assert.Contains("Initial Review", failed.Error.Hint);
    }

    [Fact]
    public async Task TransactionsPostToTheRegularPeriodNotAnOpenAdjustmentPeriod()
    {
        Assert.True((await postgres.RunAsync("""{"key":"runner-adj0","provider":{"name":"Adjustment EMS"}}""")).Succeeded);
        await postgres.QueryAsync(async db =>
        {
            var providerId = await db.Providers.Where(row => row.LegalName == "Adjustment EMS").Select(row => row.Id).SingleAsync();
            var december = new AccountingPeriod
            {
                ProviderId = providerId, Name = "202512", StartDate = new DateTime(2025, 12, 1), EndDate = new DateTime(2025, 12, 31), IsOpen = false
            };
            db.AccountingPeriods.Add(december);
            await db.SaveChangesAsync();
            db.AccountingPeriods.Add(new AccountingPeriod
            {
                ProviderId = providerId, Name = "-202512", StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31),
                IsOpen = true, AdjustmentForAccountingPeriodId = december.Id
            });
            return await db.SaveChangesAsync();
        });

        var report = await postgres.RunAsync("""
            {"key":"runner-adj","provider":{"name":"Adjustment EMS"},"encounters":[{"dateOfService":"2026-01-10","charges":[{"hcpcs":"A0429"}]}]}
            """);

        Assert.True(report.Succeeded, report.Error?.ToString());
        var period = await postgres.QueryAsync(db => db.EncounterTransactions
            .Where(row => row.Encounter!.LegacyAccountId == "SEED-SPEC-runner-adj").Select(row => row.AccountingPeriod!).SingleAsync());
        Assert.Null(period.AdjustmentForAccountingPeriodId);
        Assert.Equal("202601", period.Name);
    }

    [Fact]
    public async Task CleanLeavesNoOrphanedCreditGroups()
    {
        var report = await postgres.RunAsync("""
            {"key":"runner-clean","encounters":[{"status":"Pending","charges":[{"key":"b","hcpcs":"A0429"}],
              "credits":[{"amount":10.00,"chargeKey":"b"},{"amount":5.00,"type":"Manual_Contractual_Allowance","chargeKey":"b","denialCodes":["CO45"]}]}]}
            """);
        Assert.True(report.Succeeded, report.Error?.ToString());
        Assert.True(await postgres.QueryAsync(db => db.EncounterTransactionCreditGroups.AnyAsync()));

        var (encounters, _) = await postgres.QueryAsync(db => Program.DeleteBusinessDataAsync(db, CancellationToken.None));

        Assert.True(encounters > 0);
        Assert.Equal([0, 0, 0, 0, 0], await postgres.QueryAsync(async db => new[]
        {
            await db.Encounters.CountAsync(), await db.Patients.CountAsync(), await db.EncounterTransactions.CountAsync(),
            await db.EncounterTransactionCreditGroups.CountAsync(), await db.EncounterTransactionServiceLines.CountAsync()
        }));
        Assert.True(await postgres.QueryAsync(db => db.Providers.AnyAsync()));
    }

    [Fact]
    public async Task ResetRequiresExplicitApproval()
    {
        var (provider, db) = DbContextFactory.Create(postgres.ConnectionString);
        await using var services = provider;
        var runner = new SpecRunner(new SeedContext(db), SpecValidator.Parse("""{"key":"runner-approval","encounters":[{}]}"""));

        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(SeedRunMode.ResetScenario));
    }

    [Fact]
    public async Task ADatabaseWithoutTheLocalMarkerIsRejectedBeforeWriting()
    {
        await postgres.SetMarkerAsync(null);
        try
        {
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                postgres.RunAsync("""{"key":"runner-marker","encounters":[{}]}"""));
            Assert.Contains("emsmart.seeder_target=local-v1", exception.Message);
        }
        finally
        {
            await postgres.SetMarkerAsync("local-v1");
        }
        Assert.Empty(await OwnedEncounterIdsAsync("SEED-SPEC-runner-marker"));
    }

    [Fact]
    public async Task EncounterProviderOverrideDoesNotInheritRootProviderIdentityOrProperties()
    {
        const string spec = """
            {
              "key": "rn-prov-ov",
              "provider": {
                "name": "Root Primary EMS",
                "state": "NC",
                "npi": "1999999901",
                "ein": "991234567",
                "alias": "ROOT-EMS",
                "properties": { "isAcceptingMileageOnlyCharges": true }
              },
              "encounters": [
                { "key": "e1" },
                { "key": "e2", "provider": { "name": "Encounter Override EMS" } }
              ]
            }
            """;

        var report = await postgres.RunAsync(spec);

        Assert.True(report.Succeeded, report.Error?.ToString());
        Assert.Equal(2, report.Inserted);
        await postgres.QueryAsync(async db =>
        {
            var e1 = await db.Encounters.Include(row => row.Provider)
                .SingleAsync(row => row.LegacyAccountId == "SEED-SPEC-rn-prov-ov:e1");
            var e2 = await db.Encounters.Include(row => row.Provider)
                .SingleAsync(row => row.LegacyAccountId == "SEED-SPEC-rn-prov-ov:e2");
            Assert.NotEqual(e1.ProviderId, e2.ProviderId);
            Assert.Equal("Root Primary EMS", e1.Provider!.LegalName);
            Assert.Equal("Encounter Override EMS", e2.Provider!.LegalName);
            Assert.NotEqual("1999999901", e2.Provider.Npi);
            Assert.NotEqual("991234567", e2.Provider.FederalTaxId);
            Assert.False(e2.Provider.IsAcceptingMileageOnlyCharges);
            return 0;
        });
    }

    [Fact]
    public async Task NoEncounterSpecReportsResolvedProviderAndPayorIdsOnFirstRunAndRerun()
    {
        const string spec = """
            {
              "key": "rn-noenc",
              "provider": { "name": "No-Encounter EMS", "state": "NC" },
              "payor": { "alias": "Medicare" }
            }
            """;

        var first = await postgres.RunAsync(spec);
        var second = await postgres.RunAsync(spec);

        Assert.True(first.Succeeded, first.Error?.ToString());
        Assert.True(second.Succeeded, second.Error?.ToString());
        var expectedProviderId = await postgres.QueryAsync(db => db.Providers
            .Where(row => row.LegalName == "No-Encounter EMS").Select(row => row.Id).SingleAsync());
        var expectedPayorId = await postgres.QueryAsync(db => db.Payors
            .Where(row => row.InternalName == "MEDICARE").Select(row => row.Id).SingleAsync());
        Assert.Equal(expectedProviderId, first.Entities.ProviderId);
        Assert.Equal(expectedPayorId, first.Entities.PayorId);
        Assert.Equal(expectedProviderId, second.Entities.ProviderId);
        Assert.Equal(expectedPayorId, second.Entities.PayorId);
    }

    [Fact]
    public async Task ExplicitUnsetOverridesArePreservedOnInsert()
    {
        const string spec = """
            {
              "key": "rn-ov-empty",
              "provider": { "name": "Empty Override EMS", "properties": { "accountManager": "" } },
              "encounters": [{ "key": "a", "properties": { "stepId": null } }]
            }
            """;

        var report = await postgres.RunAsync(spec);

        Assert.True(report.Succeeded, report.Error?.ToString());
        await postgres.QueryAsync(async db =>
        {
            var encounter = await db.Encounters.Include(row => row.Provider)
                .SingleAsync(row => row.LegacyAccountId == "SEED-SPEC-rn-ov-empty:a");
            Assert.Equal("", encounter.Provider!.AccountManager);
            Assert.Null(encounter.StepId);
            return 0;
        });
    }

    [Fact]
    public async Task GenericEntityNameFallbackRespectsSuppliedForeignKeys()
    {
        const string spec = """
            {
              "key": "rn-fkname",
              "entities": [
                { "key": "p1", "type": "Provider", "values": { "LegalName": "FK Scope Prov 1", "DisplayName": "FK Scope Prov 1" } },
                { "key": "p2", "type": "Provider", "values": { "LegalName": "FK Scope Prov 2", "DisplayName": "FK Scope Prov 2" } },
                { "type": "AccountingPeriod", "linkTo": "p1", "values": { "Name": "202607", "StartDate": "2026-07-01", "EndDate": "2026-07-31", "IsOpen": true } },
                { "type": "AccountingPeriod", "linkTo": "p2", "values": { "Name": "202607", "StartDate": "2026-07-01", "EndDate": "2026-07-31", "IsOpen": true } }
              ]
            }
            """;

        var report = await postgres.RunAsync(spec);

        Assert.True(report.Succeeded, report.Error?.ToString());
        Assert.Equal(2, await postgres.QueryAsync(db => db.AccountingPeriods.CountAsync(row => row.Name == "202607")));
    }

    [Fact]
    public async Task GenericEntityCanLinkDirectlyToEncounterScopedProviderPayorAndPatient()
    {
        const string spec = """
            {
              "key": "rn-enclnk",
              "provider": { "name": "Scoped Link Root EMS", "state": "NC" },
              "encounters": [
                { "key": "e1" },
                { "key": "e2", "provider": { "name": "Scoped Link Override EMS", "state": "NC" } }
              ],
              "entities": [
                { "type": "AccountingPeriod", "linkTo": "e1.provider", "values": { "Name": "202608", "StartDate": "2026-08-01", "EndDate": "2026-08-31", "IsOpen": true } },
                { "type": "AccountingPeriod", "linkTo": "e2.provider", "values": { "Name": "202608", "StartDate": "2026-08-01", "EndDate": "2026-08-31", "IsOpen": true } }
              ]
            }
            """;

        var report = await postgres.RunAsync(spec);

        Assert.True(report.Succeeded, report.Error?.ToString());
        await postgres.QueryAsync(async db =>
        {
            var periods = await db.AccountingPeriods.Include(row => row.Provider)
                .Where(row => row.Name == "202608")
                .Select(row => row.Provider!.LegalName)
                .OrderBy(name => name)
                .ToListAsync();
            Assert.Equal(["Scoped Link Override EMS", "Scoped Link Root EMS"], periods);
            return 0;
        });
    }

    [Fact]
    public async Task GenericPatientCoverageFillsApprovalReadySubscriberDefaultsAndRespectsExplicitOverrides()
    {
        const string spec = """
            {
              "key": "rn-cov-ok",
              "provider": "Coverage Test EMS",
              "encounters": [
                { "key": "e1", "status": "Approved", "payor": "MEDICARE" },
                { "key": "e2", "status": "New", "payor": "MEDICARE", "properties": { "isDefaultHcpcsModifier": false, "hcpcsModifiers": "GM" } }
              ],
              "entities": [
                {
                  "key": "c1",
                  "type": "PatientCoverage",
                  "linkTo": { "PatientId": "e1.patient", "PayorId": "e1.payor" },
                  "values": { "policyNumber": "MEM-1001" }
                },
                {
                  "key": "c2",
                  "type": "PatientCoverage",
                  "linkTo": { "PatientId": "e1.patient", "PayorId": "e1.payor" },
                  "values": { "policyNumber": "MEM-1002", "firstName": null, "coverageType": "Liability" }
                }
              ]
            }
            """;

        var report = await postgres.RunAsync(spec);

        Assert.True(report.Succeeded, report.Error?.ToString());
        await postgres.QueryAsync(async db =>
        {
            var encounter = await db.Encounters
                .Include(row => row.PrimaryPayor)
                .Include(row => row.Patient).ThenInclude(p => p!.PatientCoverages)
                .SingleAsync(row => row.LegacyAccountId == "SEED-SPEC-rn-cov-ok:e1");
            Assert.True(encounter.IsDefaultHcpcsModifier);
            Assert.Equal("RH", encounter.HcpcsModifiers);

            var overriddenEncounter = await db.Encounters
                .SingleAsync(row => row.LegacyAccountId == "SEED-SPEC-rn-cov-ok:e2");
            Assert.False(overriddenEncounter.IsDefaultHcpcsModifier);
            Assert.Equal("GM", overriddenEncounter.HcpcsModifiers);

            var patient = encounter.Patient!;
            var c1 = patient.PatientCoverages!.Single(c => c.PolicyNumber == "MEM-1001");
            Assert.Equal(1, c1.Order);
            Assert.Equal(encounter.PrimaryPayor!.PayorTypeId, c1.PayorTypeId);
            Assert.Equal(CoverageType.Primary, c1.CoverageType);
            Assert.Equal(patient.FirstName, c1.FirstName);
            Assert.Equal(patient.LastName, c1.LastName);
            Assert.Equal(patient.Gender, c1.Gender);
            Assert.Equal(patient.BirthDate, c1.BirthDate);
            Assert.Equal(patient.ResidenceAddress1, c1.Address1);
            Assert.Equal(patient.ResidenceCity, c1.City);
            Assert.Equal(patient.ResidenceState, c1.State);
            Assert.Equal(patient.ResidenceZipCode, c1.ZipCode);

            var c2 = patient.PatientCoverages!.Single(c => c.PolicyNumber == "MEM-1002");
            Assert.Equal(2, c2.Order);
            Assert.Equal(CoverageType.Liability, c2.CoverageType);
            Assert.Null(c2.FirstName);
            Assert.Equal(patient.LastName, c2.LastName);
            return 0;
        });
    }

    private Task<int> MarkAsFormerSeederEncounterAsync(string identity) => postgres.QueryAsync(async db =>
    {
        (await db.Encounters.SingleAsync(row => row.LegacyAccountId == identity)).LegacySystem = SpecRunner.FormerSeedLegacySystem;
        return await db.SaveChangesAsync();
    });

    private Task<int[]> OwnedEncounterIdsAsync(string prefix) => postgres.QueryAsync(db => db.Encounters
        .Where(row => row.LegacyAccountId == prefix || row.LegacyAccountId!.StartsWith(prefix + ":"))
        .Select(row => row.Id).ToArrayAsync());

    private Task<int[]> CountRowsAsync() => postgres.QueryAsync(async db => new[]
    {
        await db.Encounters.CountAsync(), await db.Patients.CountAsync(), await db.Providers.CountAsync(), await db.Payors.CountAsync(),
        await db.EncounterTransactions.CountAsync(), await db.EncounterNotes.CountAsync(), await db.Set<EncounterTag>().CountAsync(),
        await db.Set<DenialCode>().CountAsync(), await db.Diagnoses.CountAsync(), await db.Charges.CountAsync()
    });
}
