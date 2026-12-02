# SeedDataV2 Enhanced Builder Architecture

This document explains the architecture and code flow of the Enhanced Builder Pattern used in the SeedDataV2 seeder system.

## Overview

The seeder uses a layered architecture with three main concepts:

1. **Builders** - Low-level entity creation with fluent API
2. **Presets** - Reusable configuration patterns for common scenarios
3. **Orchestrators** - High-level coordination that auto-resolves dependencies

```mermaid
%%{init: {'theme':'dark', 'themeVariables': { 'fontSize':'18px', 'fontFamily':'arial'}}}%%
flowchart TB
    subgraph Scenarios["Scenarios (Entry Points)"]
        RS[RealisticPopulationScenario]
        FT[FocusedTestScenario]
        QD[QuickDevScenario]
    end

    subgraph Orchestrators["Orchestrators (High-Level)"]
        EO[EncounterOrchestrator]
        DR[DependencyResolver]
    end

    subgraph Presets["Presets (Configurations)"]
        EP[EncounterPresets]
        PP[PatientPresets]
        PrP[ProviderPresets]
    end

    subgraph Builders["Builders (Entity Creation)"]
        EB[EncounterBuilder]
        PB[PatientBuilder]
        PrB[ProviderBuilder]
        OB[Other Builders...]
    end

    subgraph Core["Core Infrastructure"]
        BC[BuilderContext]
        FC[FakerConstants]
        EBB[EntityBuilderBase]
    end

    RS --> EO
    FT --> EO
    QD --> EO
    EO --> DR
    EO --> EP
    DR --> PP
    DR --> PrP
    EP --> EB
    PP --> PB
    PrP --> PrB
    EB --> EBB
    PB --> EBB
    PrB --> EBB
    EBB --> BC
    EP --> FC
    PP --> FC
```

## Code Flow: Creating a Realistic Encounter

Here's the sequence of operations when creating a single encounter:

```mermaid
%%{init: {'theme':'dark', 'themeVariables': { 'fontSize':'18px', 'fontFamily':'arial'}}}%%
sequenceDiagram
    participant S as Scenario
    participant O as Orchestrator
    participant DR as DependencyResolver
    participant P as Presets
    participant B as Builders
    participant C as BuilderContext
    participant DB as Database

    S->>O: CreateRealisticEncounter(profile)
    O->>DR: ResolveEncounterDependencies(profile)

    Note over DR: Resolve in parallel where possible
    DR->>C: GetOrCreateSingle<Provider>
    C->>DB: Check if exists
    DB-->>C: Not found
    DR->>B: new ProviderBuilder().Apply911ProviderDefaults()
    B->>DB: Save Provider

    DR->>C: GetOrCreateSingle<Patient>
    DR->>P: ApplyGeriatricProfile() / ApplyPediatricProfile()
    P->>B: Configure PatientBuilder
    B->>DB: Save Patient

    DR->>C: GetOrCreateSingle<Payor>
    DR->>C: GetOrCreateSingle<LevelOfService>
    DR->>C: GetOrCreateSingle<ResponseType>

    DR-->>O: EncounterDependencies

    O->>B: new EncounterBuilder()
    O->>P: ApplyCardiacEmergency() / ApplyRoutineTransport()
    P->>B: Configure EncounterBuilder
    O->>B: AddDiagnoses(), AddCharges(), AddNotes()
    B->>DB: Save Encounter

    O-->>S: Encounter (complete with all relations)
```

## Builder Pattern Architecture

The builder pattern uses a base class with fluent methods:

```mermaid
%%{init: {'theme':'dark', 'themeVariables': { 'fontSize':'18px', 'fontFamily':'arial'}}}%%
classDiagram
    class EntityBuilderBase~TEntity~ {
        #BuilderContext _context
        #Faker _faker
        #TEntity _entity
        +Context BuilderContext
        +Faker Faker
        +BuildDefault() TEntity
        +Build() Task~TEntity~
        +BuildWithoutSave() TEntity
        #LazyInit() void
        #WithProperty() TBuilder
        #SetNavigation() TBuilder
    }

    class EncounterBuilder {
        +WithStatus(status) EncounterBuilder
        +WithProvider(provider) EncounterBuilder
        +WithPatient(patient) EncounterBuilder
        +WithDiagnoses(count) EncounterBuilder
        +WithCharges(count) EncounterBuilder
        +WithNotes(configs) EncounterBuilder
    }

    class PatientBuilder {
        +WithAge(age) PatientBuilder
        +WithCoverages(count) PatientBuilder
        +ApplyElderlyPatientDefaults() PatientBuilder
        +ApplyPediatricDefaults() PatientBuilder
    }

    class ProviderBuilder {
        +WithState(state) ProviderBuilder
        +WithBillingRulesEnabled() ProviderBuilder
        +ApplyBillingRulesTestDefaults() ProviderBuilder
    }

    EntityBuilderBase <|-- EncounterBuilder
    EntityBuilderBase <|-- PatientBuilder
    EntityBuilderBase <|-- ProviderBuilder
```

## Presets as Extension Methods

Presets are implemented as extension methods that configure builders:

```mermaid
%%{init: {'theme':'dark', 'themeVariables': { 'fontSize':'18px', 'fontFamily':'arial'}}}%%
flowchart LR
    subgraph EncounterPresets
        RT[ApplyRoutineTransport]
        TS[ApplyTraumaScenario]
        CE[ApplyCardiacEmergency]
        IT[ApplyInterfacilityTransfer]
        PT[ApplyPediatricTransport]
    end

    subgraph PatientPresets
        GP[ApplyGeriatricProfile]
        YA[ApplyYoungAdultProfile]
        PP[ApplyPediatricProfile]
        MC[WithMedicareCoverage]
        DC[WithDualCoverage]
    end

    subgraph ProviderPresets
        P911[Apply911ProviderDefaults]
        PA[ApplyPrivateAmbulanceDefaults]
        HB[ApplyHospitalBasedDefaults]
    end

    EB[EncounterBuilder] --> RT
    EB --> TS
    EB --> CE
    EB --> IT
    EB --> PT

    PB[PatientBuilder] --> GP
    PB --> YA
    PB --> PP
    PB --> MC
    PB --> DC

    PrB[ProviderBuilder] --> P911
    PrB --> PA
    PrB --> HB
```

## Encounter Profile Mix Strategies

The orchestrator supports different mix strategies for batch generation:

```mermaid
%%{init: {'theme':'dark', 'themeVariables': { 'fontSize':'18px', 'fontFamily':'arial'}}}%%
pie showData
    title Realistic Mix Strategy Distribution
    "Routine BLS" : 60
    "ALS Emergencies" : 20
    "Interfacility Transfer" : 10
    "Trauma" : 5
    "Cardiac" : 5
```

```mermaid
%%{init: {'theme':'dark', 'themeVariables': { 'fontSize':'18px', 'fontFamily':'arial'}}}%%
pie showData
    title Emergency Mix Strategy Distribution
    "Cardiac" : 35
    "Trauma" : 25
    "Respiratory" : 20
    "Neurological" : 10
    "Pediatric" : 10
```

## GetOrCreateSingle Pattern

The `GetOrCreateSingle` pattern ensures idempotency and supports both standalone and integrated usage:

```mermaid
%%{init: {'theme':'dark', 'themeVariables': { 'fontSize':'18px', 'fontFamily':'arial'}}}%%
flowchart TD
    Start[GetOrCreateSingle Called] --> CheckCache{Check Context Cache}
    CheckCache -->|Found| ReturnCached[Return Cached Entity]
    CheckCache -->|Not Found| CheckDB{Check Database}
    CheckDB -->|Found| CacheIt[Cache in Context]
    CacheIt --> ReturnDB[Return DB Entity]
    CheckDB -->|Not Found| Create[Call Factory Function]
    Create --> Save[Save to Database]
    Save --> Register[Register in Context Cache]
    Register --> ReturnNew[Return New Entity]

    style Start fill:#4a9eff
    style ReturnCached fill:#2ecc71
    style ReturnDB fill:#2ecc71
    style ReturnNew fill:#2ecc71
```

## Dependency Resolution Flow

The DependencyResolver creates entities in the correct order:

```mermaid
%%{init: {'theme':'dark', 'themeVariables': { 'fontSize':'18px', 'fontFamily':'arial'}}}%%
flowchart TD
    subgraph "Level 0 - No Dependencies"
        LOS[LevelOfService]
        RT[ResponseType]
        T[Track]
        S[Step]
    end

    subgraph "Level 1 - Basic Dependencies"
        Pay[Payor]
        Loc[Location]
        Tax[TaxonomyCode]
        PC[ProcessingCenter]
    end

    subgraph "Level 2 - Provider/Patient"
        Prov[Provider]
        Pat[Patient]
    end

    subgraph "Level 3 - Encounter"
        Enc[Encounter]
    end

    subgraph "Level 4 - Encounter Children"
        ED[EncounterDiagnosis]
        ET[EncounterTransaction]
        EN[EncounterNote]
    end

    LOS --> Enc
    RT --> Enc
    T --> Enc
    S --> Enc
    Pay --> Pat
    Pay --> Enc
    Loc --> Enc
    Tax --> Prov
    PC --> Prov
    Prov --> Enc
    Pat --> Enc
    Enc --> ED
    Enc --> ET
    Enc --> EN
```

## Usage Examples

### Simple: Using Presets Directly

```csharp
// Create a cardiac emergency encounter
var encounter = await new EncounterBuilder(context)
    .ApplyCardiacEmergency()
    .WithProvider(provider)
    .WithPatient(patient)
    .Build();
```

### Intermediate: Using Orchestrator

```csharp
// Create a single encounter with auto-resolved dependencies
var orchestrator = new EncounterOrchestrator(context);
var encounter = await orchestrator.CreateRealisticEncounter(
    profile: EncounterProfile.TraumaAls,
    diagnosisCount: 3,
    chargeCount: 5);
```

### Advanced: Using Scenarios

```csharp
// Seed a realistic population of 100 encounters
var scenario = new RealisticPopulationScenario(context,
    encounterCount: 100,
    mixStrategy: EncounterMixStrategy.Realistic);
await scenario.Execute();
```

## Adding New Presets

To add a new preset:

1. **Choose the right file** - `EncounterPresets.cs`, `PatientPresets.cs`, or `ProviderPresets.cs`

2. **Create an extension method**:
```csharp
public static async Task<EncounterBuilder> ApplyMyNewScenario(this EncounterBuilder builder)
{
    // Get or create dependent entities
    var responseType = await builder.Context.GetOrCreateSingle<ResponseType>(
        r => r.Name == "MyType",
        r => r.Name == "MyType",
        async () => await new ResponseTypeBuilder(builder.Context)
            .WithName("MyType")
            .Build());

    // Configure the builder
    return builder
        .WithResponseType(responseType)
        .WithStatus(EncounterStatus.Approved)
        // ... other configurations
        ;
}
```

3. **Add to the orchestrator** if needed (EncounterOrchestrator.cs)

## File Structure

```
SeedDataV2/
├── Core/
│   ├── BuilderContext.cs         # Entity caching and lookup
│   ├── EntityBuilderBase.cs      # Base class for all builders
│   ├── FakerConstants.cs         # Shared constants and Faker instance
│   └── ScenarioBase.cs           # Base class for scenarios
├── Builders/
│   ├── EncounterBuilder.cs       # 34+ entity builders
│   ├── PatientBuilder.cs
│   ├── ProviderBuilder.cs
│   └── ...
├── Presets/
│   ├── EncounterPresets.cs       # Encounter configuration presets
│   ├── PatientPresets.cs         # Patient profile presets
│   └── ProviderPresets.cs        # Provider type presets
├── Orchestrators/
│   ├── EncounterDependencies.cs  # Dependency container + enums
│   ├── DependencyResolver.cs     # Auto-resolves all dependencies
│   └── EncounterOrchestrator.cs  # High-level encounter generation
└── Scenarios/
    ├── BasicDataScenario.cs      # Seeds lookup tables
    ├── RealisticPopulationScenario.cs
    ├── FocusedTestScenario.cs
    └── QuickDevScenario.cs
```
