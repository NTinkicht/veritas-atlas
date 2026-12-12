# Verification record: VER-P0-14

**Row:** PRODUCT.md section 3, VER-P0-14 (explainable confidence/uncertainty labels based on available quality signals; separate score from truth and avoid falsely precise confidence; required tests: reproducible score fixtures, sensitivity, missing inputs, confidence degradation on stale/contradictory records).
**Verdict:** VERIFIED
**Evidence commit:** `6bec4b6` (main after #497) plus the golden matrix tests added by this change. Implementation history: slice 1 (pure labeler), slice 2 #218 (HTTP view).
**CI:** the final head of this change's PR carries its own Veritas Atlas CI run (see the PR). Local results are in the PR description.
**Authority:** per PRODUCT.md section 6 decision 2 this record is authoritative only once merged after independent non-author review. Authored by Claude; a non-author reviewer must gate it.

Production code: `apps/api/VeritasAtlas.Domain/Provenance/ConfidenceLabeler.cs` (pure deterministic labeler, coarse `ConfidenceBand` Insufficient/Low/Medium/High, stable `ConfidenceReasons` codes, null signal means unavailable and is never defaulted), `apps/api/VeritasAtlas.Api/Controllers/TenantClaimConfidenceController.cs` (`POST api/v1/tenant-claims/confidence`, stateless, tenant from the token only, exactly one workflow role, bounded fields, `evidenceVerified` always false, no numeric score), `apps/api/VeritasAtlas.Domain/Provenance/PublicVisibilityRules.cs` (`IsPublicConfidence`: only exact band names are public). Tests are in `tests/VeritasAtlas.Api.Tests/`; all are pure or in-memory HTTP tests.

## Traceability: required test category -> test evidence

| Required category | Test evidence |
|---|---|
| Reproducible score fixtures | `ConfidenceLabelerGoldenMatrixTests.cs` `GoldenFixture_BandAndReasonsAreExactAndReproducible` (15 fixtures, exact band and ordered reasons, each evaluated three times); `ConfidenceLabelerTests.cs` `CleanMultiSource_IsHigh_AndReproducible`, `ReasonCodes_ExactAndOrdered_ForEachSignal`; endpoint `TenantClaimConfidenceEndpointTests.cs` `MapsSignalsToBandsAndReasonsInRequestOrderWithoutClaimingVerification` |
| Sensitivity | `ConfidenceLabelerGoldenMatrixTests.cs` `EachNegativeSignal_StrictlyDegradesAnOtherwiseIdenticalCleanRecord`, `ExhaustiveGrid_IsMonotoneAndNeverEmitsInsufficientWhenSupportedAndComplete` (every combination of five negative signals at levels 0/1/2 for one and two sources: ceiling reached only with no negative signal; conflict or superseded always Low); `ConfidenceLabelerTests.cs` `Monotone_AddingNegativeSignalNeverRaisesBand`, `SingleSource_CapsAtMedium` |
| Missing inputs | `ConfidenceLabelerGoldenMatrixTests.cs` `MissingIsNeverTreatedAsZero_ForEverySignal` (null gives Insufficient/`input_missing`, zero gives High, for each of the seven signals); `ConfidenceLabelerTests.cs` `AnyMissingInput_IsInsufficient_NeverDefaulted`; endpoint `OmittedCountsAreNeverDefaultedAndACallerSuppliedTenantIsIgnored`; fixture "missing beats no support" |
| Degradation on stale/contradictory records | golden fixtures "stale multi", "stale single floors at low", "unknown freshness single", "conflict multi", "superseded single", "conflict plus stale never below low"; `ConfidenceLabelerTests.cs` `ConflictOrSuperseded_CapsAtLow`, `StaleUnknownUnresolved_EachDegradeOneBand_FlooredAtLow`; Insufficient is reserved for missing inputs or no support (degradation floors at Low) |
| Score separate from truth; no falsely precise confidence | `ConfidenceLabelerGoldenMatrixTests.cs` `Magnitude_DoesNotChangeTheBand_NoFalsePrecision` (counts 1..int.MaxValue do not move the band beyond the one/two-source and zero/non-zero thresholds), `PublicConfidence_AcceptsOnlyExactBandNames_NoNumericScore`; `ConfidenceLabelerTests.cs` `BandIsCoarse_NoNumericScoreExposed`; endpoint test asserts `evidenceVerified` false and no `score` property |
| Negative API tests | `TenantClaimConfidenceEndpointTests.cs` `RefusesAnonymousWrongTenantAndWrongRoleBeforeLabeling`, `RejectsInvalidBodiesWithAStableCode`; `ConfidenceLabelerTests.cs` `NegativeCounts_Rejected` |

## Residual gaps

1. The legacy `ConfidenceService` (`apps/api/VeritasAtlas.Infrastructure/Services/ConfidenceService.cs`) writes a hard-coded 0.75 / High `ConfidenceScore` row. It is registered in DI but no controller or other code calls it, so no user-visible path emits it. It is falsely precise and should be deleted or replaced. Removal touches the DI root (`ServiceCollectionExtensions.cs`) and is deliberately not done in this verification change; it needs its own follow-up.
2. The labeler takes caller-supplied counts. Deriving those counts from stored evidence, contradiction graph and freshness gate (and persisting labels) belongs to VER-P0-15 (answer/report composition) and VER-P0-17 (UI).
3. Band thresholds (one versus two independent sources) are a documented deterministic policy, not a calibrated probability; no calibration claim is made.
4. This record verifies VER-P0-14 only; no other row is claimed.
