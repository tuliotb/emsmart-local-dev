# SeedDataV2 Builder Guide

Use this checklist when adding or updating builders so seeded data respects EF Core constraints.

## Builder checklist
1. Start from the EF configuration (`src/Infrastructure/Persistence/Configurations/*Configuration.cs`) and list:
   - Required properties (`IsRequired()`).
   - Max lengths (`HasMaxLength(...)`).
   - Required foreign keys and relationships.
2. In `BuildDefault()`:
   - Set values for all required scalar fields (strings, enums, dates).
   - Keep string lengths within `HasMaxLength` (or let the base validator trim).
   - Prefer `FakerConstants` for ranges and shared formats.
3. For required foreign keys:
   - If the related entity should exist already, use `_context.GetRandom<T>()` and throw with `NoEntitiesFoundMessage<T>()` when missing.
   - If the related entity can be created on the fly, create it via builder and set the navigation property.
4. When creating children with `BuildWithoutSave()`:
   - Always set required navigation properties (e.g., `WithEncounter(...)`).
   - Ensure any required dependent lookups exist (categories, types, etc.).
5. Add fluent helpers for common required fields:
   - `WithX(...)` for required values.
   - `EnableX()/DisableX()` for boolean flags.
6. If you add a required field to an entity:
   - Update the builder default value.
   - Add a fluent `With...` method.
   - Update any presets that should include it.

## Helpful utilities
- `BuilderContext.GetOrCreateSingle` / `GetOrCreateSingleByName` for idempotent lookups.
- `BuilderContext.GetOrCreateMultiple` / `GetOrCreateMultipleByName` for batch lookups.
- `BuilderExtensions.WithOptional` for optional fluent setters.
- Base builder validation now checks required fields and FK presence before save.
