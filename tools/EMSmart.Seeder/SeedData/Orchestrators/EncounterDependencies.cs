using EMSmartApi.Domain.Entities;
using EMSmartCommon.Enums;

namespace EMSmartApi.Infrastructure.Persistence.SeedDataV2.Orchestrators;

/// <summary>
/// Container for all dependencies required to create a complete encounter.
/// This class is populated by DependencyResolver and consumed by EncounterOrchestrator.
/// </summary>
public class EncounterDependencies
{
    /// <summary>
    /// The provider associated with this encounter.
    /// </summary>
    public required Provider Provider { get; set; }

    /// <summary>
    /// The patient for this encounter.
    /// </summary>
    public required Patient Patient { get; set; }

    /// <summary>
    /// The primary payor for billing.
    /// </summary>
    public required Payor PrimaryPayor { get; set; }

    /// <summary>
    /// The location used for reporting/billing division.
    /// </summary>
    public Location? ReportingDivisionLocation { get; set; }

    /// <summary>
    /// The origin location (pickup).
    /// </summary>
    public Location? OriginLocation { get; set; }

    /// <summary>
    /// The destination location (dropoff).
    /// </summary>
    public Location? DestinationLocation { get; set; }

    /// <summary>
    /// The workflow track for this encounter.
    /// </summary>
    public Track? Track { get; set; }

    /// <summary>
    /// The current workflow step.
    /// </summary>
    public Step? Step { get; set; }

    /// <summary>
    /// The level of service (BLS, ALS, etc.).
    /// </summary>
    public required LevelOfService LevelOfService { get; set; }

    /// <summary>
    /// The response type (Emergency, Non-Emergency).
    /// </summary>
    public required ResponseType ResponseType { get; set; }

    /// <summary>
    /// State selected for this encounter's service area/patient geography.
    /// </summary>
    public UsStateCode? ServiceState { get; set; }

    /// <summary>
    /// Vehicle assigned to this encounter (optional).
    /// </summary>
    public Vehicle? Vehicle { get; set; }
}

/// <summary>
/// Encounter profile types for different clinical scenarios.
/// Used by EncounterOrchestrator to select appropriate presets.
/// </summary>
public enum EncounterProfile
{
    /// <summary>
    /// Routine BLS non-emergency transport.
    /// </summary>
    RoutineBls,

    /// <summary>
    /// Trauma emergency with ALS care.
    /// </summary>
    TraumaAls,

    /// <summary>
    /// Cardiac emergency (chest pain, MI, etc.).
    /// </summary>
    CardiacEmergency,

    /// <summary>
    /// Interfacility transfer between hospitals.
    /// </summary>
    InterfacilityTransfer,

    /// <summary>
    /// Pediatric emergency transport.
    /// </summary>
    Pediatric,

    /// <summary>
    /// Respiratory emergency (asthma, COPD exacerbation).
    /// </summary>
    RespiratoryEmergency,

    /// <summary>
    /// Neurological emergency (stroke, seizure).
    /// </summary>
    NeurologicalEmergency
}

public enum SeedAgeBand { Infant, Pediatric, Adult, Geriatric }

/// <summary>
/// Mix strategies for batch encounter generation.
/// Controls the distribution of encounter types in generated sets.
/// </summary>
public enum EncounterMixStrategy
{
    /// <summary>
    /// Real-world distribution: 60% routine, 20% ALS, 10% transfers, etc.
    /// </summary>
    Realistic,

    /// <summary>
    /// All routine BLS transports.
    /// </summary>
    AllRoutine,

    /// <summary>
    /// All emergency ALS transports.
    /// </summary>
    AllEmergency,

    /// <summary>
    /// Equal distribution across all profile types.
    /// </summary>
    Diverse,

    /// <summary>
    /// Focus on cardiac emergencies for testing.
    /// </summary>
    CardiacFocus,

    /// <summary>
    /// Focus on trauma scenarios for testing.
    /// </summary>
    TraumaFocus
}