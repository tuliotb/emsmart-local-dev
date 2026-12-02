using System.Text.Json;
using EMSmartApi.Application.Common.Extensions;
using EMSmartApi.Domain.Entities;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Builders;
using EMSmartApi.Infrastructure.Persistence.SeedDataV2.Core;
using EMSmartCommon.Enums;
using Microsoft.EntityFrameworkCore;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.ReferenceData;

/// <summary>
/// Imports the curated local reference-data profile from stage JSON exports.
/// Source IDs are used only during this import to remap FKs; inserted entities keep local identity values.
/// </summary>
public sealed class ReferenceDataImporter
{
    private static readonly DateTime ActiveDiagnosisCutoffDate = new(2026, 6, 26);
    private static readonly string[] ImportTableNames =
    {
        "charge_type", "charge_category", "payor_type", "payor_financial_class", "payor_parent_organization",
        "clearinghouse", "level_of_service", "taxonomy", "vehicle_type", "processing_center", "epcr_vendor",
        "hcpcs_code", "diagnosis", "collection_agency", "remark_code", "charge", "track", "payor",
        "submission_type", "step", "track_step_configuration", "payor_clearinghouse", "charge_payor_setting"
    };

    private readonly BuilderContext _context;
    private readonly ReferenceDataProfile _profile;
    private readonly string _sourceDirectory;
    private readonly ReferenceDataImportResult _result;
    private readonly ReferenceDataIdMap _idMap = new();
    private readonly List<(string Table, int SourceId, object Entity)> _pendingIdMappings = new();
    private readonly Dictionary<string, List<JsonElement>> _tableCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<int, JsonElement>> _sourceIdIndexes = new(StringComparer.OrdinalIgnoreCase);
    private CancellationToken _cancellationToken;

    public ReferenceDataImporter(BuilderContext context, ReferenceDataProfile profile)
    {
        _context = context;
        _profile = profile;
        _sourceDirectory = ReferenceDataProfileLoader.ResolveSourceDirectory(profile);
        _result = new ReferenceDataImportResult
        {
            ProfileName = profile.Name,
            ProfileVersion = profile.Version
        };
    }

    public static async Task<ReferenceDataImportResult> ImportAsync(
        BuilderContext context,
        string profileNameOrPath = ReferenceDataProfileLoader.DefaultProfileName,
        CancellationToken cancellationToken = default)
    {
        var profile = ReferenceDataProfileLoader.Load(profileNameOrPath);
        return await new ReferenceDataImporter(context, profile).ImportAsync(cancellationToken);
    }

    public async Task<ReferenceDataImportResult> ImportAsync(CancellationToken cancellationToken = default)
    {
        var ct = cancellationToken.CanBeCanceled ? cancellationToken : _context.CancellationToken;
        ct.ThrowIfCancellationRequested();
        _cancellationToken = ct;
        Console.WriteLine($"  → Importing curated reference data profile '{_profile.Name}'...");

        await PrimeTableCacheAsync(ct);
        var selection = BuildSelection();

        await ImportBaseLookups(selection, ct);
        await ImportCharges(selection, ct);
        await ImportTracks(selection, ct);
        await ImportPayors(selection, ct);
        await ImportTrackStepConfigurations(selection, ct);
        await ImportPayorClearinghouses(selection, ct);
        await ImportChargePayorSettings(selection, ct);

        if (GetTableProfile("payor_modifier_override").Skip)
        {
            _result.CountSkipped("payor_modifier_override", "profile-skip");
            _result.AddWarning("Skipped payor_modifier_override because location_type is not included in stage-current and location_type_id cannot be safely remapped.");
        }

        foreach (var warning in _result.ToRunWarnings())
        {
            Console.WriteLine($"    ⚠ {warning}");
        }

        return _result;
    }

    private ReferenceDataSelection BuildSelection()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var selection = new ReferenceDataSelection();

        selection.Set("charge_type", SelectRows("charge_type"));
        selection.Set("charge_category", SelectRows("charge_category"));
        selection.Set("payor_type", SelectRows("payor_type"));
        selection.Set("payor_financial_class", SelectRows("payor_financial_class"));
        selection.Set("payor_parent_organization", SelectRows("payor_parent_organization"));
        selection.Set("clearinghouse", SelectRows("clearinghouse"));
        selection.Set("level_of_service", SelectRows("level_of_service"));
        selection.Set("taxonomy", SelectRows("taxonomy"));
        selection.Set("vehicle_type", SelectRows("vehicle_type"));
        selection.Set("processing_center", SelectRows("processing_center"));
        selection.Set("epcr_vendor", SelectRows("epcr_vendor"));
        selection.Set("hcpcs_code", SelectRows("hcpcs_code"));
        selection.Set("diagnosis", SelectRows("diagnosis", IsActiveDiagnosis));
        selection.Set("collection_agency", SelectRows("collection_agency"));
        selection.Set("remark_code", SelectRows("remark_code"));

        var selectedChargeTypeIds = selection.SourceIds("charge_type");
        var selectedChargeCategoryIds = selection.SourceIds("charge_category");
        var selectedHcpcsIds = selection.SourceIds("hcpcs_code");
        var charges = SelectRows("charge", row =>
        {
            if (!selectedHcpcsIds.Contains(GetRequiredInt(row, "hcpcs_code_id")))
            {
                return false;
            }

            if (!selectedChargeTypeIds.Contains(GetRequiredInt(row, "charge_type_id")))
            {
                return false;
            }

            var chargeCategoryId = GetNullableInt(row, "charge_category_id");
            return !chargeCategoryId.HasValue || selectedChargeCategoryIds.Contains(chargeCategoryId.Value);
        });
        selection.Set("charge", charges);

        var tracks = SelectRows("track", row => TryParseEnum<TrackType>(GetString(row, "type"), out _));
        selection.Set("track", tracks);
        var selectedTrackIds = selection.SourceIds("track");

        var selectedPayorTypeIds = selection.SourceIds("payor_type");
        var selectedFinancialClassIds = selection.SourceIds("payor_financial_class");
        var payors = SelectRows("payor", row =>
            selectedPayorTypeIds.Contains(GetRequiredInt(row, "payor_type_id"))
            && selectedFinancialClassIds.Contains(GetRequiredInt(row, "payor_financial_class_id")));
        selection.Set("payor", payors);

        var selectedSubmissionCandidates = SelectRows("submission_type", row => TryParseEnum<SubmissionTypeOutputFormat>(GetString(row, "output_format"), out _));
        var selectedSubmissionIds = selectedSubmissionCandidates.Select(row => GetRequiredInt(row, "id")).ToHashSet();

        var stepCandidates = SelectRows("step");
        var selectedStepIds = stepCandidates.Select(row => GetRequiredInt(row, "id")).ToHashSet();

        var trackStepProfile = GetTableProfile("track_step_configuration");
        var trackStepConfigurations = SelectRows(
            "track_step_configuration",
            row => selectedTrackIds.Contains(GetRequiredInt(row, "track_id"))
                && GetNullableInt(row, "step_id") is { } stepId
                && !IsJunkName(LookupName("step", stepId))
                && (IsNull(row, "submission_type_id") || selectedSubmissionIds.Contains(GetNullableInt(row, "submission_type_id")!.Value)),
            trackStepProfile.MaxRows);

        var referencedStepIds = trackStepConfigurations
            .Select(row => GetNullableInt(row, "step_id"))
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .ToHashSet();
        var referencedSubmissionIds = trackStepConfigurations
            .Select(row => GetNullableInt(row, "submission_type_id"))
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .ToHashSet();

        selection.Set("step", MergeSelectedRows("step", stepCandidates, referencedStepIds));
        selection.Set("submission_type", MergeSelectedRows("submission_type", selectedSubmissionCandidates, referencedSubmissionIds));
        selection.Set("track_step_configuration", trackStepConfigurations);

        var selectedChargeIds = selection.SourceIds("charge");
        var selectedPayorIds = selection.SourceIds("payor");
        var selectedClearinghouseIds = selection.SourceIds("clearinghouse");

        selection.Set("payor_clearinghouse", SelectRows(
            "payor_clearinghouse",
            row => selectedPayorIds.Contains(GetRequiredInt(row, "payor_id"))
                && selectedClearinghouseIds.Contains(GetRequiredInt(row, "clearinghouse_id"))
                && OptionalReferenceSurvived(row, "primary_professional_track_id", selectedTrackIds)
                && OptionalReferenceSurvived(row, "secondary_professional_track_id", selectedTrackIds)
                && OptionalReferenceSurvived(row, "primary_institutional_track_id", selectedTrackIds)
                && OptionalReferenceSurvived(row, "secondary_institutional_track_id", selectedTrackIds)));

        selection.Set("charge_payor_setting", SelectRows(
            "charge_payor_setting",
            row => selectedChargeIds.Contains(GetRequiredInt(row, "charge_id"))
                && selectedPayorIds.Contains(GetRequiredInt(row, "payor_id"))));

        return selection;
    }

    private async Task ImportBaseLookups(ReferenceDataSelection selection, CancellationToken ct)
    {
        var existingChargeTypes = await LoadExistingAsync(_context.DbContext.ChargeTypes, e => e.Name!, ct);
        foreach (var row in selection.Rows("charge_type"))
        {
            UpsertAndMap(row, "charge_type", existingChargeTypes, GetRequiredString(row, "name"), _context.DbContext.ChargeTypes,
                () => new ChargeType(),
                entity =>
                {
                    entity.Name = Trim(GetRequiredString(row, "name"), 128);
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                });
        }
        await FlushPendingIdMappingsAsync(ct);

        var existingChargeCategories = await LoadExistingAsync(_context.DbContext.ChargeCategories, e => e.Name!, ct);
        foreach (var row in selection.Rows("charge_category"))
        {
            UpsertAndMap(row, "charge_category", existingChargeCategories, GetRequiredString(row, "name"), _context.DbContext.ChargeCategories,
                () => new ChargeCategory(),
                entity =>
                {
                    entity.Name = Trim(GetRequiredString(row, "name"), 128)!;
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                });
        }
        await FlushPendingIdMappingsAsync(ct);

        var existingPayorTypes = await LoadExistingAsync(_context.DbContext.PayorTypes, e => e.Name!, ct);
        foreach (var row in selection.Rows("payor_type"))
        {
            UpsertAndMap(row, "payor_type", existingPayorTypes, GetRequiredString(row, "name"), _context.DbContext.PayorTypes,
                () => new PayorType(),
                entity =>
                {
                    entity.Name = Trim(GetRequiredString(row, "name"), 128);
                    entity.PaymentSourceCode = Trim(GetRequiredString(row, "payment_source_code"), 4);
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                });
        }
        await FlushPendingIdMappingsAsync(ct);

        var existingPayorFinancialClasses = await LoadExistingAsync(_context.DbContext.PayorFinancialClasses, e => e.Name!, ct);
        foreach (var row in selection.Rows("payor_financial_class"))
        {
            UpsertAndMap(row, "payor_financial_class", existingPayorFinancialClasses, GetRequiredString(row, "name"), _context.DbContext.PayorFinancialClasses,
                () => new PayorFinancialClass(),
                entity =>
                {
                    entity.Name = Trim(GetRequiredString(row, "name"), 128);
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                    entity.IntegrationId = GetNullableInt(row, "integration_id") ?? entity.IntegrationId;
                });
        }
        await FlushPendingIdMappingsAsync(ct);

        var existingParentPayorOrganizations = await LoadExistingAsync(_context.DbContext.ParentPayorOrganizations, e => e.Name!, ct);
        foreach (var row in selection.Rows("payor_parent_organization"))
        {
            UpsertAndMap(row, "payor_parent_organization", existingParentPayorOrganizations, GetRequiredString(row, "name"), _context.DbContext.ParentPayorOrganizations,
                () => new ParentPayorOrganization(),
                entity =>
                {
                    entity.Name = Trim(GetRequiredString(row, "name"), 128);
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                });
        }
        await FlushPendingIdMappingsAsync(ct);

        var existingClearinghouses = await LoadExistingAsync(_context.DbContext.Clearinghouses, e => e.Name!, ct);
        foreach (var row in selection.Rows("clearinghouse"))
        {
            UpsertAndMap(row, "clearinghouse", existingClearinghouses, GetRequiredString(row, "name"), _context.DbContext.Clearinghouses,
                () => new Clearinghouse(),
                entity =>
                {
                    entity.Name = Trim(GetRequiredString(row, "name"), 64);
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                });
        }
        await FlushPendingIdMappingsAsync(ct);

        var existingLevelsOfService = await LoadExistingAsync(_context.DbContext.LevelsOfService, e => e.Name!, ct);
        foreach (var row in selection.Rows("level_of_service"))
        {
            UpsertAndMap(row, "level_of_service", existingLevelsOfService, GetRequiredString(row, "name"), _context.DbContext.LevelsOfService,
                () => new LevelOfService(),
                entity =>
                {
                    entity.Name = Trim(GetRequiredString(row, "name"), 128);
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                    entity.IsAppliedToAllProviders = GetBool(row, "is_applied_to_all_providers", true);
                });
        }
        await FlushPendingIdMappingsAsync(ct);

        var existingTaxonomyCodes = await LoadExistingAsync(_context.DbContext.TaxonomyCodes, e => e.Code!, ct);
        foreach (var row in selection.Rows("taxonomy"))
        {
            UpsertAndMap(row, "taxonomy", existingTaxonomyCodes, GetRequiredString(row, "code"), _context.DbContext.TaxonomyCodes,
                () => new TaxonomyCode(),
                entity =>
                {
                    entity.Code = Trim(GetRequiredString(row, "code"), 32);
                    entity.Description = Trim(GetString(row, "description") ?? string.Empty, 512);
                });
        }
        await FlushPendingIdMappingsAsync(ct);

        var existingVehicleTypes = await LoadExistingAsync(_context.DbContext.VehicleTypes, e => e.Name!, ct);
        foreach (var row in selection.Rows("vehicle_type"))
        {
            UpsertAndMap(row, "vehicle_type", existingVehicleTypes, GetRequiredString(row, "name"), _context.DbContext.VehicleTypes,
                () => new VehicleType(),
                entity =>
                {
                    entity.Name = Trim(GetRequiredString(row, "name"), 128);
                    entity.NemsisV3Value = Trim(GetRequiredString(row, "nemsis_v3_value"), 16);
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                });
        }
        await FlushPendingIdMappingsAsync(ct);

        var existingProcessingCenters = await LoadExistingAsync(_context.DbContext.ProcessingCenters, e => e.Name!, ct);
        foreach (var row in selection.Rows("processing_center"))
        {
            UpsertAndMap(row, "processing_center", existingProcessingCenters, GetRequiredString(row, "name"), _context.DbContext.ProcessingCenters,
                () => new ProcessingCenter(),
                entity =>
                {
                    entity.Name = Trim(GetRequiredString(row, "name"), 128);
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                });
        }
        await FlushPendingIdMappingsAsync(ct);

        var existingEPcrVendors = await LoadExistingAsync(_context.DbContext.EPcrVendors, e => e.Name!, ct);
        foreach (var row in selection.Rows("epcr_vendor"))
        {
            UpsertAndMap(row, "epcr_vendor", existingEPcrVendors, GetRequiredString(row, "name"), _context.DbContext.EPcrVendors,
                () => new EPcrVendor(),
                entity =>
                {
                    entity.Name = Trim(GetRequiredString(row, "name"), 64);
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                });
        }
        await FlushPendingIdMappingsAsync(ct);

        var existingHcpcsCodes = await LoadExistingAsync(_context.DbContext.HcpcsCodes, e => e.Code!, ct);
        foreach (var row in selection.Rows("hcpcs_code"))
        {
            UpsertAndMap(row, "hcpcs_code", existingHcpcsCodes, GetRequiredString(row, "code"), _context.DbContext.HcpcsCodes,
                () => new HcpcsCode(),
                entity =>
                {
                    entity.Code = Trim(GetRequiredString(row, "code"), 16);
                    entity.Description = Trim(GetRequiredString(row, "description"), 512);
                });
        }
        await FlushPendingIdMappingsAsync(ct);

        var existingDiagnoses = await LoadExistingAsync(_context.DbContext.Diagnoses, e => e.Description!, ct);
        foreach (var row in selection.Rows("diagnosis"))
        {
            var description = GetString(row, "description");
            if (string.IsNullOrWhiteSpace(description))
            {
                _result.CountSkipped("diagnosis", "missing-description");
                continue;
            }

            UpsertAndMap(row, "diagnosis", existingDiagnoses, description, _context.DbContext.Diagnoses,
                () => new Diagnosis(),
                entity =>
                {
                    entity.Icd10Code = Trim(GetRequiredString(row, "icd10_code"), 32);
                    entity.Description = Trim(description, 512);
                    entity.PolicyDescription = Trim(GetString(row, "policy_description"), 512);
                    entity.EffectiveOnDate = GetDate(row, "effective_on_date") ?? DateTime.MinValue.SetKindUnspecified();
                    entity.EffectiveUntilDate = GetDate(row, "effective_until_date") ?? new DateTime(9999, 12, 31).SetKindUnspecified();
                    entity.IntegrationId = GetNullableInt(row, "integration_id") ?? entity.IntegrationId;
                });
        }
        await FlushPendingIdMappingsAsync(ct);

        var existingCollectionAgencies = await LoadExistingAsync(_context.DbContext.CollectionAgencies, e => e.Name!, ct);
        foreach (var row in selection.Rows("collection_agency"))
        {
            UpsertAndMap(row, "collection_agency", existingCollectionAgencies, GetRequiredString(row, "name"), _context.DbContext.CollectionAgencies,
                () => new CollectionAgency(),
                entity =>
                {
                    entity.Name = Trim(GetRequiredString(row, "name"), 128);
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                });
        }
        await FlushPendingIdMappingsAsync(ct);

        var existingRemarkCodes = await LoadExistingAsync(_context.DbContext.RemarkCodes, e => e.Code!, ct);
        foreach (var row in selection.Rows("remark_code"))
        {
            UpsertAndMap(row, "remark_code", existingRemarkCodes, GetRequiredString(row, "code"), _context.DbContext.RemarkCodes,
                () => new RemarkCode(),
                entity =>
                {
                    entity.Code = Trim(GetRequiredString(row, "code"), 16);
                    entity.Description = Trim(GetRequiredString(row, "description"), 128);
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                });
        }
        await FlushPendingIdMappingsAsync(ct);

        var existingSteps = await LoadExistingAsync(_context.DbContext.Steps, e => e.Name!, ct);
        foreach (var row in selection.Rows("step"))
        {
            UpsertAndMap(row, "step", existingSteps, GetRequiredString(row, "name"), _context.DbContext.Steps,
                () => new Step(),
                entity =>
                {
                    entity.Name = Trim(GetRequiredString(row, "name"), 32);
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                });
        }
        await FlushPendingIdMappingsAsync(ct);

        var existingSubmissionTypes = await LoadExistingAsync(_context.DbContext.SubmissionTypes, e => e.Name!, ct);
        foreach (var row in selection.Rows("submission_type"))
        {
            if (!TryParseEnum<SubmissionTypeOutputFormat>(GetRequiredString(row, "output_format"), out var outputFormat))
            {
                _result.CountSkipped("submission_type", "invalid-output-format");
                continue;
            }

            UpsertAndMap(row, "submission_type", existingSubmissionTypes, GetRequiredString(row, "name"), _context.DbContext.SubmissionTypes,
                () => new SubmissionType(),
                entity =>
                {
                    entity.Name = Trim(GetRequiredString(row, "name"), 128);
                    entity.OutputFormat = outputFormat;
                    entity.Settings = GetRawJson(row, "settings") ?? "{}";
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                });
        }
        await FlushPendingIdMappingsAsync(ct);
    }

    private async Task ImportCharges(ReferenceDataSelection selection, CancellationToken ct)
    {
        var existingCharges = await LoadExistingAsync(
            _context.DbContext.Charges,
            e => (e.GeneralDescription!, e.BillingDescription!),
            ct);

        foreach (var row in selection.Rows("charge"))
        {
            if (!_idMap.TryGet("hcpcs_code", GetRequiredInt(row, "hcpcs_code_id"), out var hcpcsId)
                || !_idMap.TryGet("charge_type", GetRequiredInt(row, "charge_type_id"), out var chargeTypeId))
            {
                _result.CountSkipped("charge", "missing-required-fk");
                continue;
            }

            var chargeCategoryId = _idMap.GetOptional("charge_category", GetNullableInt(row, "charge_category_id"));
            if (!IsNull(row, "charge_category_id") && chargeCategoryId is null)
            {
                _result.CountSkipped("charge", "missing-charge-category");
                continue;
            }

            if (!TryParseEnum<ChargeSystemCode>(GetRequiredString(row, "system_code"), out var systemCode))
            {
                _result.CountSkipped("charge", "invalid-system-code");
                continue;
            }

            var generalDescription = Trim(GetRequiredString(row, "general_description"), 32)!;
            var billingDescription = Trim(GetRequiredString(row, "billing_description"), 32)!;

            UpsertAndMap(row, "charge", existingCharges, (generalDescription, billingDescription), _context.DbContext.Charges,
                () => new Charge(),
                entity =>
                {
                    entity.GeneralDescription = generalDescription;
                    entity.BillingDescription = billingDescription;
                    entity.HcpcsCodeId = hcpcsId;
                    entity.ChargeTypeId = chargeTypeId;
                    entity.ChargeCategoryId = chargeCategoryId;
                    entity.SystemCode = systemCode;
                    entity.IsMileageQuantityAutoUpdated = GetBool(row, "is_mileage_quantity_auto_updated", false);
                    entity.IsAppliedToAllProviders = GetBool(row, "is_applied_to_all_providers", true);
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                });
        }

        await FlushPendingIdMappingsAsync(ct);
    }

    private async Task ImportTracks(ReferenceDataSelection selection, CancellationToken ct)
    {
        var pendingNextTrackUpdates = new List<(Track Track, int? SourceNextTrackId)>();
        var existingTracks = await LoadExistingAsync(_context.DbContext.Tracks, e => e.Name!, ct);

        foreach (var row in selection.Rows("track"))
        {
            if (!TryParseEnum<TrackType>(GetRequiredString(row, "type"), out var type))
            {
                _result.CountSkipped("track", "invalid-type");
                continue;
            }

            var sourceInterestChargeId = GetNullableInt(row, "interest_charge_id");
            var interestChargeId = _idMap.GetOptional("charge", sourceInterestChargeId);
            if (sourceInterestChargeId.HasValue && interestChargeId is null)
            {
                _result.CountSkipped("track", "missing-interest-charge");
                continue;
            }

            Track? importedTrack = null;
            UpsertAndMap(row, "track", existingTracks, GetRequiredString(row, "name"), _context.DbContext.Tracks,
                () => new Track(),
                entity =>
                {
                    importedTrack = entity;
                    entity.Name = Trim(GetRequiredString(row, "name"), 32);
                    entity.Type = type;
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                    entity.IsTimePaymentTrack = GetBool(row, "is_time_payment_track", false);
                    entity.IsStatementNeverSent = GetBool(row, "is_statement_never_sent", false);
                    entity.IsAppliedToAllProviders = GetBool(row, "is_applied_to_all_providers", true);
                    entity.IsEncounterMovedToNextTrack = GetBool(row, "is_encounter_moved_to_the_next_track", false);
                    entity.AfterNumberOfDays = GetNullableShort(row, "after_number_of_days");
                    entity.IsInterestChargeAdded = GetBool(row, "is_interest_charge_added", false);
                    entity.InterestChargeId = interestChargeId;
                    entity.AnnualPercentageRate = GetNullableDecimal(row, "annual_percentage_rate");
                    entity.AccrueFrom = TryParseEnum<TrackAccrueFrom>(GetString(row, "accrue_from"), out var accrueFrom) ? (TrackAccrueFrom?)accrueFrom : null;
                    entity.IntegrationId = GetNullableInt(row, "integration_id") ?? entity.IntegrationId;
                    entity.IsExcludedFromReportingDivision = GetBool(row, "is_excluded_from_reporting_division", false);
                });

            if (importedTrack is not null)
            {
                pendingNextTrackUpdates.Add((importedTrack, GetNullableInt(row, "next_track_id")));
            }
        }

        // Flush now so newly-created tracks receive their real Ids before the self-referencing
        // next_track_id fixup below resolves target tracks via _idMap.
        await FlushPendingIdMappingsAsync(ct);

        foreach (var (track, sourceNextTrackId) in pendingNextTrackUpdates)
        {
            if (!sourceNextTrackId.HasValue)
            {
                continue;
            }

            var nextTrackId = _idMap.GetOptional("track", sourceNextTrackId);
            if (nextTrackId is null)
            {
                _result.CountSkipped("track.next_track_id", "missing-target-track");
                continue;
            }

            track.NextTrackId = nextTrackId;
        }

        await _context.DbContext.SaveChangesAsync(ct);
    }

    private async Task ImportPayors(ReferenceDataSelection selection, CancellationToken ct)
    {
        var existingPayors = await LoadExistingAsync(_context.DbContext.Payors, e => e.InternalName!, ct);

        foreach (var row in selection.Rows("payor"))
        {
            if (!_idMap.TryGet("payor_type", GetRequiredInt(row, "payor_type_id"), out var payorTypeId)
                || !_idMap.TryGet("payor_financial_class", GetRequiredInt(row, "payor_financial_class_id"), out var financialClassId))
            {
                _result.CountSkipped("payor", "missing-required-fk");
                continue;
            }

            var parentOrganizationId = _idMap.GetOptional("payor_parent_organization", GetNullableInt(row, "payor_parent_organization_id"));
            if (!IsNull(row, "payor_parent_organization_id") && parentOrganizationId is null)
            {
                _result.CountSkipped("payor", "missing-parent-organization");
                continue;
            }

            var address = FakeReferenceAddressProvider.ForPayorName(GetRequiredString(row, "internal_name"));
            var internalName = Trim(GetRequiredString(row, "internal_name"), 64)!;
            var externalName = Trim(GetRequiredString(row, "external_name"), 64)!;

            UpsertAndMap(row, "payor", existingPayors, internalName, _context.DbContext.Payors,
                () => new Payor(),
                entity =>
                {
                    entity.InternalName = internalName;
                    entity.ExternalName = externalName;
                    entity.EffectiveOnDate = GetDate(row, "effective_on_date") ?? DateTime.MinValue.SetKindUnspecified();
                    entity.EffectiveUntilDate = GetDate(row, "effective_until_date") ?? new DateTime(9999, 12, 31).SetKindUnspecified();
                    entity.PayorTypeId = payorTypeId;
                    entity.PayorFinancialClassId = financialClassId;
                    entity.PayorParentOrganizationId = parentOrganizationId;
                    entity.PrimaryAddress1 = address.Address1;
                    entity.PrimaryCity = address.City;
                    entity.PrimaryState = address.State;
                    entity.PrimaryZipCode = address.ZipCode;
                    entity.PrimaryCounty = address.County;
                    entity.PrimaryContactName = address.ContactName;
                    entity.PrimaryPhone1 = address.Phone;
                    entity.PrimaryEmail = address.Email;
                    entity.IsEnabled = GetBool(row, "is_enabled", true);
                    entity.IsAdvancedVerificationRequired = GetBool(row, "is_advanced_verification_required", false);
                    entity.IsSelfPay = GetBool(row, "is_self_pay", internalName.Equals("BILL PATIENT", StringComparison.OrdinalIgnoreCase));
                    entity.IsPolicyNumberRequired = GetBool(row, "is_policy_number_required", false);
                    entity.IsPolicyNumberUnique = GetBool(row, "is_policy_number_unique", false);
                    entity.IsGuarantorRequired = GetBool(row, "is_guarantor_required", false);
                    entity.IsReleaseSignatureInformationRequired = GetBool(row, "is_release_signature_information_required", false);
                    entity.IsAssignmentBenefitsSignatureRequired = GetBool(row, "is_assignment_benefits_signature_required", false);
                    entity.IsDefaultAssignmentPaymentAccepted = GetBool(row, "is_default_assignment_payment_accepted", true);
                    entity.IsPcsOnFileRequired = GetBool(row, "is_pcs_on_file_required", false);
                    entity.IsPriorAuthorizationRequired = GetBool(row, "is_prior_authorization_required", false);
                    entity.IsOriginZipInPriorAuth = GetBool(row, "is_origin_zip_in_prior_auth", false);
                    entity.IsClearinghouseSettingsEnabled = GetBool(row, "is_clearinghouse_settings_enabled", false);
                    entity.IsQuantityRestricted = GetBool(row, "is_quantity_restricted", false);
                    entity.IsAutoPostingEnabled = GetBool(row, "is_auto_posting_enabled", false);
                    entity.IsIvrEligible = GetBool(row, "is_ivr_eligible", false);
                    entity.IsFractionalMileageAccepted = GetBool(row, "is_fractional_mileage_accepted", true);
                    entity.AcceptFractionalMileageAsOfDosDate = GetDate(row, "accept_fractional_mileage_as_of_dos_date") ?? new DateTime(2011, 1, 1).SetKindUnspecified();
                    entity.MinimumMileage = GetNullableDecimal(row, "minimum_mileage");
                    entity.MaximumMileage = GetNullableDecimal(row, "maximum_mileage");
                    entity.PrimaryProfessionalTrackId = _idMap.GetOptional("track", GetNullableInt(row, "primary_professional_track_id"));
                    entity.SecondaryProfessionalTrackId = _idMap.GetOptional("track", GetNullableInt(row, "secondary_professional_track_id"));
                    entity.PrimaryInstitutionalTrackId = _idMap.GetOptional("track", GetNullableInt(row, "primary_institutional_track_id"));
                    entity.SecondaryInstitutionalTrackId = _idMap.GetOptional("track", GetNullableInt(row, "secondary_institutional_track_id"));
                    entity.IsPolicyNumberMaskApplied = GetBool(row, "is_policy_number_mask_applied", false);
                    entity.PolicyNumberMask = Trim(GetString(row, "policy_number_mask"), 64);
                    entity.IsGroupNumberMaskApplied = GetBool(row, "is_group_number_mask_applied", false);
                    entity.GroupNumberMask = Trim(GetString(row, "group_number_mask"), 64);
                    entity.GroupNumberRequirement = TryParseEnum<GroupNumberRequirement>(GetString(row, "group_number_requirement"), out var groupRequirement)
                        ? groupRequirement
                        : GroupNumberRequirement.Optional;
                    entity.PolicyNumberPrefix = Trim(GetString(row, "policy_number_prefix") ?? string.Empty, 16) ?? string.Empty;
                    entity.GroupNumberPrefix = Trim(GetString(row, "group_number_prefix") ?? string.Empty, 16) ?? string.Empty;
                    entity.IsChargeLumped = GetBool(row, "is_charge_lumped", false);
                    entity.IsChargeCombined = GetBool(row, "is_charge_combined", false);
                    entity.IsChargeCombinedByHcpcsCode = GetBool(row, "is_charge_combined_by_hcpcs_code", false);
                    entity.IntegrationId = GetNullableInt(row, "integration_id") ?? entity.IntegrationId;
                });
        }

        await FlushPendingIdMappingsAsync(ct);
    }

    private async Task ImportTrackStepConfigurations(ReferenceDataSelection selection, CancellationToken ct)
    {
        var existingConfigurations = await LoadExistingAsync(
            _context.DbContext.TrackStepConfigurations,
            e => (e.TrackId, e.Order),
            ct);

        foreach (var row in selection.Rows("track_step_configuration"))
        {
            if (!_idMap.TryGet("track", GetRequiredInt(row, "track_id"), out var trackId)
                || !_idMap.TryGet("step", GetRequiredInt(row, "step_id"), out var stepId))
            {
                _result.CountSkipped("track_step_configuration", "missing-required-fk");
                continue;
            }

            var submissionTypeId = _idMap.GetOptional("submission_type", GetNullableInt(row, "submission_type_id"));
            if (!IsNull(row, "submission_type_id") && submissionTypeId is null)
            {
                _result.CountSkipped("track_step_configuration", "missing-submission-type");
                continue;
            }

            var order = GetShort(row, "order", 1);
            UpsertAndMap(row, "track_step_configuration", existingConfigurations, (trackId, order), _context.DbContext.TrackStepConfigurations,
                () => new TrackStepConfiguration(),
                entity =>
                {
                    entity.TrackId = trackId;
                    entity.Order = order;
                    entity.AfterNumberOfDays = GetShort(row, "after_number_of_days", 0);
                    entity.StepId = stepId;
                    entity.IsAgingReset = GetBool(row, "is_aging_reset", false);
                    entity.IsSetInCollections = GetBool(row, "is_set_in_collections", false);
                    entity.IsSetInWageGarnishment = GetBool(row, "is_set_in_wage_garnishment", false);
                    entity.IsSetInDebtSetOff = GetBool(row, "is_set_in_debt_set_off", false);
                    entity.IsEncounterForSubmissionTypeQueued = GetBool(row, "is_encounter_for_submission_type_queued", false);
                    entity.SubmissionTypeId = submissionTypeId;
                    entity.IsInterestChargeAdded = GetBool(row, "is_interest_charge_added", false);
                    entity.LetterCode1 = Trim(GetString(row, "letter_code_1"), 4);
                    entity.LetterCode2 = Trim(GetString(row, "letter_code_2"), 4);
                    entity.AdditionalModifier = Trim(GetString(row, "additional_modifier"), 4);
                });
        }

        await FlushPendingIdMappingsAsync(ct);
    }

    private async Task ImportPayorClearinghouses(ReferenceDataSelection selection, CancellationToken ct)
    {
        var existingPayorClearinghouses = await LoadExistingAsync(
            _context.DbContext.PayorClearinghouses,
            e => (e.PayorId, e.ClearinghouseId, e.ClearinghousePayorId),
            ct);

        foreach (var row in selection.Rows("payor_clearinghouse"))
        {
            if (!_idMap.TryGet("payor", GetRequiredInt(row, "payor_id"), out var payorId)
                || !_idMap.TryGet("clearinghouse", GetRequiredInt(row, "clearinghouse_id"), out var clearinghouseId))
            {
                _result.CountSkipped("payor_clearinghouse", "missing-required-fk");
                continue;
            }

            if (!TryMapOptional("track", row, "primary_professional_track_id", out var primaryProfessionalTrackId)
                || !TryMapOptional("track", row, "secondary_professional_track_id", out var secondaryProfessionalTrackId)
                || !TryMapOptional("track", row, "primary_institutional_track_id", out var primaryInstitutionalTrackId)
                || !TryMapOptional("track", row, "secondary_institutional_track_id", out var secondaryInstitutionalTrackId))
            {
                _result.CountSkipped("payor_clearinghouse", "missing-track-fk");
                continue;
            }

            var clearinghousePayorId = Trim(GetString(row, "clearinghouse_payor_id") ?? string.Empty, 16) ?? string.Empty;
            UpsertAndMap(row, "payor_clearinghouse", existingPayorClearinghouses, ((int?)payorId, (int?)clearinghouseId, clearinghousePayorId), _context.DbContext.PayorClearinghouses,
                () => new PayorClearinghouse(),
                entity =>
                {
                    entity.PayorId = payorId;
                    entity.ClearinghouseId = clearinghouseId;
                    entity.ClearinghousePayorId = clearinghousePayorId;
                    entity.PrimaryProfessionalTrackId = primaryProfessionalTrackId;
                    entity.SecondaryProfessionalTrackId = secondaryProfessionalTrackId;
                    entity.PrimaryInstitutionalTrackId = primaryInstitutionalTrackId;
                    entity.SecondaryInstitutionalTrackId = secondaryInstitutionalTrackId;
                });
        }

        await FlushPendingIdMappingsAsync(ct);
    }

    private async Task ImportChargePayorSettings(ReferenceDataSelection selection, CancellationToken ct)
    {
        var validHcpcsCodes = (await _context.DbContext.HcpcsCodes.Select(h => h.Code).ToListAsync(ct))
            .Where(code => !string.IsNullOrWhiteSpace(code)).ToHashSet(StringComparer.Ordinal);
        var existingChargePayorSettings = await LoadExistingAsync(
            _context.DbContext.ChargePayorSettings,
            e => (e.ChargeId, e.PayorId),
            ct);

        foreach (var row in selection.Rows("charge_payor_setting"))
        {
            if (!_idMap.TryGet("charge", GetRequiredInt(row, "charge_id"), out var chargeId)
                || !_idMap.TryGet("payor", GetRequiredInt(row, "payor_id"), out var payorId))
            {
                _result.CountSkipped("charge_payor_setting", "missing-required-fk");
                continue;
            }

            var overrideHcpcsCode = Trim(GetString(row, "override_hcpcs_code"), 16) ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(overrideHcpcsCode)
                && !validHcpcsCodes.Contains(overrideHcpcsCode))
            {
                _result.CountSkipped("charge_payor_setting", "override-hcpcs-code-not-found");
                continue;
            }

            UpsertAndMap(row, "charge_payor_setting", existingChargePayorSettings, (chargeId, payorId), _context.DbContext.ChargePayorSettings,
                () => new ChargePayorSetting(),
                entity =>
                {
                    entity.ChargeId = chargeId;
                    entity.PayorId = payorId;
                    entity.OverrideHcpcsCode = overrideHcpcsCode;
                });
        }

        await FlushPendingIdMappingsAsync(ct);
    }

    /// <summary>
    /// Loads every existing row for a table once, keyed by its natural key, so callers can do
    /// update-or-add decisions against an in-memory dictionary instead of one query per row.
    /// Entities come back tracked (default EF tracking) so in-place property updates are picked
    /// up by the eventual <see cref="FlushPendingIdMappingsAsync"/> SaveChangesAsync call.
    /// </summary>
    private static async Task<Dictionary<TKey, TEntity>> LoadExistingAsync<TEntity, TKey>(
        DbSet<TEntity> dbSet,
        Func<TEntity, TKey> keySelector,
        CancellationToken ct)
        where TEntity : class
        where TKey : notnull
    {
        var existing = new Dictionary<TKey, TEntity>();
        foreach (var entity in await dbSet.ToListAsync(ct))
        {
            existing.TryAdd(keySelector(entity), entity);
        }

        return existing;
    }

    /// <summary>
    /// Applies the create-or-update decision in memory against the preloaded <paramref name="existing"/>
    /// dictionary. Does not hit the database; new entities are staged via <see cref="DbSet{TEntity}.Add"/>
    /// and the source-to-local id mapping is deferred until <see cref="FlushPendingIdMappingsAsync"/> saves
    /// the table and generated ids become available.
    /// </summary>
    private void UpsertAndMap<TEntity, TKey>(
        JsonElement row,
        string table,
        Dictionary<TKey, TEntity> existing,
        TKey key,
        DbSet<TEntity> dbSet,
        Func<TEntity> create,
        Action<TEntity> apply)
        where TEntity : class
        where TKey : notnull
    {
        var sourceId = GetRequiredInt(row, "id");
        if (existing.TryGetValue(key, out var entity))
        {
            apply(entity);
            _result.CountReused(table);
        }
        else
        {
            entity = create();
            apply(entity);
            dbSet.Add(entity);
            existing[key] = entity;
            _result.CountImported(table);
        }

        _context.Register(entity);
        _pendingIdMappings.Add((table, sourceId, entity));
    }

    /// <summary>
    /// Persists all upserts staged for the current table in a single SaveChangesAsync call, then
    /// resolves the deferred source-to-local id mappings now that generated ids are available.
    /// </summary>
    private async Task FlushPendingIdMappingsAsync(CancellationToken ct)
    {
        if (_pendingIdMappings.Count == 0)
        {
            return;
        }

        await _context.DbContext.SaveChangesAsync(ct);
        foreach (var (table, sourceId, entity) in _pendingIdMappings)
        {
            _idMap.Add(table, sourceId, GetEntityId(entity));
        }
        _pendingIdMappings.Clear();
    }

    private List<JsonElement> SelectRows(string table, Func<JsonElement, bool>? predicate = null, int? explicitMaxRows = null)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var profile = GetTableProfile(table);
        if (profile.Skip)
        {
            if (!string.IsNullOrWhiteSpace(profile.SkipReason))
            {
                _result.AddWarning($"Skipped {table}: {profile.SkipReason}");
            }
            return new List<JsonElement>();
        }

        var rows = LoadTable(table)
            .Where(row => HasPositiveSourceId(table, row))
            .Where(IsEnabled)
            .Where(row => !IsJunkRow(row))
            .Where(row => predicate?.Invoke(row) ?? true)
            .ToList();

        if (profile.SourceIds.Count > 0)
        {
            var byId = new Dictionary<int, JsonElement>();
            foreach (var row in rows)
            {
                var id = GetRequiredInt(row, "id");
                if (!byId.TryAdd(id, row))
                {
                    _result.CountSkipped(table, $"duplicate-source-id-{id}");
                }
            }

            var selected = profile.SourceIds.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
            foreach (var requestedId in profile.SourceIds.Where(id => !byId.ContainsKey(id)))
            {
                _result.CountSkipped(table, $"configured-id-{requestedId}-missing-or-filtered");
            }
            return selected;
        }

        var preferred = PickPreferredRows(rows, profile);
        var selectedIds = preferred.Select(row => GetRequiredInt(row, "id")).ToHashSet();
        var rest = rows.Where(row => !selectedIds.Contains(GetRequiredInt(row, "id"))).OrderBy(row => GetRequiredInt(row, "id"));
        var combined = preferred.Concat(rest).ToList();

        if (profile.IncludeAll && explicitMaxRows is null)
        {
            return combined;
        }

        var maxRows = explicitMaxRows ?? profile.MaxRows;
        return maxRows.HasValue ? combined.Take(maxRows.Value).ToList() : combined;
    }

    private List<JsonElement> MergeSelectedRows(string table, List<JsonElement> initialSelection, HashSet<int> requiredSourceIds)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (requiredSourceIds.Count == 0)
        {
            return initialSelection;
        }

        var selectedById = new Dictionary<int, JsonElement>();
        foreach (var row in initialSelection)
        {
            selectedById.TryAdd(GetRequiredInt(row, "id"), row);
        }

        var allById = SourceIdIndex(table);

        foreach (var requiredId in requiredSourceIds)
        {
            if (!selectedById.ContainsKey(requiredId) && allById.TryGetValue(requiredId, out var row))
            {
                selectedById[requiredId] = row;
            }
        }

        return selectedById.Values.OrderBy(row => GetRequiredInt(row, "id")).ToList();
    }

    private List<JsonElement> PickPreferredRows(List<JsonElement> rows, ReferenceDataTableProfile profile)
    {
        var selected = new List<JsonElement>();
        var selectedIds = new HashSet<int>();
        var names = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var codes = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var name = GetDisplayName(row);
            if (!string.IsNullOrWhiteSpace(name))
            {
                names.TryAdd(name, row);
            }

            var code = GetString(row, "code") ?? GetString(row, "icd10_code");
            if (!string.IsNullOrWhiteSpace(code))
            {
                codes.TryAdd(code, row);
            }
        }

        foreach (var preferredName in profile.PreferredNames)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (!names.TryGetValue(preferredName, out var match))
            {
                continue;
            }

            var id = GetRequiredInt(match, "id");
            if (selectedIds.Add(id))
            {
                selected.Add(match);
            }
        }

        foreach (var preferredCode in profile.PreferredCodes)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (!codes.TryGetValue(preferredCode, out var match))
            {
                continue;
            }

            var id = GetRequiredInt(match, "id");
            if (selectedIds.Add(id))
            {
                selected.Add(match);
            }
        }

        return selected;
    }

    private List<JsonElement> LoadTable(string table)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (_tableCache.TryGetValue(table, out var cached))
        {
            return cached;
        }

        var path = Path.Combine(_sourceDirectory, table + ".json");
        if (!File.Exists(path))
        {
            _result.AddWarning($"Reference data table '{table}' not found at {path}; no rows imported for this table.");
            cached = new List<JsonElement>();
            _tableCache[table] = cached;
            return cached;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException($"Reference data file '{path}' must contain a JSON array.");
        }

        cached = new List<JsonElement>();
        foreach (var row in document.RootElement.EnumerateArray())
        {
            _cancellationToken.ThrowIfCancellationRequested();
            cached.Add(row.Clone());
        }
        _tableCache[table] = cached;
        return cached;
    }

    private async Task PrimeTableCacheAsync(CancellationToken cancellationToken)
    {
        foreach (var table in ImportTableNames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(_sourceDirectory, table + ".json");
            if (!File.Exists(path))
            {
                continue;
            }

            var json = await File.ReadAllTextAsync(path, cancellationToken);
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException($"Reference data file '{path}' must contain a JSON array.");
            }

            var rows = new List<JsonElement>();
            foreach (var row in document.RootElement.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                rows.Add(row.Clone());
            }
            _tableCache[table] = rows;
        }
    }

    private string? LookupName(string table, int sourceId)
    {
        var index = SourceIdIndex(table);
        var row = index.TryGetValue(sourceId, out var match) ? match : default;
        return row.ValueKind == JsonValueKind.Undefined ? null : GetDisplayName(row);
    }

    private Dictionary<int, JsonElement> SourceIdIndex(string table)
    {
        if (_sourceIdIndexes.TryGetValue(table, out var index))
        {
            return index;
        }

        index = new Dictionary<int, JsonElement>();
        foreach (var row in LoadTable(table))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (HasPositiveSourceId(table, row) && IsEnabled(row) && !IsJunkRow(row))
            {
                index.TryAdd(GetRequiredInt(row, "id"), row);
            }
        }
        _sourceIdIndexes[table] = index;
        return index;
    }

    private ReferenceDataTableProfile GetTableProfile(string table)
    {
        return _profile.Tables.TryGetValue(table, out var tableProfile) ? tableProfile : new ReferenceDataTableProfile();
    }

    private bool OptionalReferenceSurvived(JsonElement row, string propertyName, HashSet<int> selectedSourceIds)
    {
        var sourceId = GetNullableInt(row, propertyName);
        return !sourceId.HasValue || selectedSourceIds.Contains(sourceId.Value);
    }

    private bool TryMapOptional(string table, JsonElement row, string propertyName, out int? localId)
    {
        localId = null;
        var sourceId = GetNullableInt(row, propertyName);
        if (!sourceId.HasValue)
        {
            return true;
        }

        localId = _idMap.GetOptional(table, sourceId);
        return localId.HasValue;
    }

    private bool HasPositiveSourceId(string table, JsonElement row)
    {
        var sourceId = GetNullableInt(row, "id");
        if (sourceId is > 0)
        {
            return true;
        }

        _result.CountSkipped(table, "non-positive-source-id");
        return false;
    }

    private bool IsJunkRow(JsonElement row)
    {
        return IsJunkName(GetDisplayName(row))
            || IsJunkName(GetString(row, "description"))
            || IsJunkName(GetString(row, "general_description"))
            || IsJunkName(GetString(row, "billing_description"));
    }

    private bool IsJunkName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return _profile.ExcludeNamePatterns.Any(pattern =>
            value.Contains(pattern, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsActiveDiagnosis(JsonElement row)
    {
        var code = GetString(row, "icd10_code");
        if (string.IsNullOrWhiteSpace(code) || !code.Any(char.IsLetter))
        {
            return false;
        }

        var description = GetString(row, "description");
        if (description?.Contains("Disabled", StringComparison.OrdinalIgnoreCase) == true)
        {
            return false;
        }

        var effectiveUntil = GetDate(row, "effective_until_date");
        return effectiveUntil is null || effectiveUntil.Value.Date >= ActiveDiagnosisCutoffDate.Date;
    }

    private static bool IsEnabled(JsonElement row)
    {
        return !TryGetProperty(row, "is_enabled", out var value)
            || value.ValueKind == JsonValueKind.Null
            || value.ValueKind != JsonValueKind.False;
    }

    private static string? GetDisplayName(JsonElement row)
    {
        return GetString(row, "name")
            ?? GetString(row, "internal_name")
            ?? GetString(row, "external_name")
            ?? GetString(row, "general_description")
            ?? GetString(row, "code")
            ?? GetString(row, "icd10_code");
    }

    private static bool TryGetProperty(JsonElement row, string name, out JsonElement value)
    {
        return row.TryGetProperty(name, out value) && value.ValueKind != JsonValueKind.Undefined;
    }

    private static string? GetString(JsonElement row, string propertyName)
    {
        if (!TryGetProperty(row, propertyName, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }

    private static string GetRequiredString(JsonElement row, string propertyName)
    {
        return GetString(row, propertyName)
            ?? throw new InvalidOperationException($"Reference data row is missing required property '{propertyName}'.");
    }

    private static int GetRequiredInt(JsonElement row, string propertyName)
    {
        return GetNullableInt(row, propertyName)
            ?? throw new InvalidOperationException($"Reference data row is missing required integer property '{propertyName}'.");
    }

    private static int? GetNullableInt(JsonElement row, string propertyName)
    {
        if (!TryGetProperty(row, propertyName, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var intValue))
        {
            return intValue;
        }

        return int.TryParse(value.ToString(), out var parsed) ? parsed : null;
    }

    private static short? GetNullableShort(JsonElement row, string propertyName)
    {
        var value = GetNullableInt(row, propertyName);
        return value.HasValue ? (short)value.Value : null;
    }

    private static short GetShort(JsonElement row, string propertyName, short defaultValue)
    {
        return GetNullableShort(row, propertyName) ?? defaultValue;
    }

    private static decimal? GetNullableDecimal(JsonElement row, string propertyName)
    {
        if (!TryGetProperty(row, propertyName, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var decimalValue))
        {
            return decimalValue;
        }

        return decimal.TryParse(value.ToString(), out var parsed) ? parsed : null;
    }

    private static bool GetBool(JsonElement row, string propertyName, bool defaultValue)
    {
        if (!TryGetProperty(row, propertyName, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return defaultValue;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(value.GetString(), out var parsed) => parsed,
            _ => defaultValue
        };
    }

    private static bool IsNull(JsonElement row, string propertyName)
    {
        return !TryGetProperty(row, propertyName, out var value) || value.ValueKind == JsonValueKind.Null;
    }

    private static DateTime? GetDate(JsonElement row, string propertyName)
    {
        var value = GetString(row, propertyName);
        return DateTime.TryParse(value, out var date) ? date.SetKindUnspecified() : null;
    }

    private static string? GetRawJson(JsonElement row, string propertyName)
    {
        return TryGetProperty(row, propertyName, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.GetRawText()
            : null;
    }

    private static string? Trim(string? value, int maxLength)
    {
        if (value is null)
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static bool TryParseEnum<TEnum>(string? value, out TEnum result)
        where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            result = default;
            return false;
        }

        return Enum.TryParse(value, ignoreCase: true, out result);
    }

    private static int GetEntityId(object entity)
    {
        var idProperty = entity.GetType().GetProperty("Id")
            ?? throw new InvalidOperationException($"{entity.GetType().Name} does not have an Id property.");
        return (int)(idProperty.GetValue(entity) ?? 0);
    }

    private sealed class ReferenceDataSelection
    {
        private readonly Dictionary<string, List<JsonElement>> _rows = new(StringComparer.OrdinalIgnoreCase);

        public void Set(string table, List<JsonElement> rows) => _rows[table] = rows;

        public List<JsonElement> Rows(string table)
        {
            return _rows.TryGetValue(table, out var rows) ? rows : new List<JsonElement>();
        }

        public HashSet<int> SourceIds(string table)
        {
            return Rows(table).Select(row => GetRequiredInt(row, "id")).ToHashSet();
        }
    }
}