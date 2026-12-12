# Verification record: VER-P0-13

**Row:** PRODUCT.md section 3, VER-P0-13 (evidence/claim contradiction graph showing agreeing, conflicting, superseded and unresolved information with clear attribution; required tests: deterministic minimal pairs, entity collisions, negations, conflicting dates, false-positive and uncertainty tests).
**Verdict:** VERIFIED
**Evidence commit:** `ebcee08` (main after #481) plus the minimal-pair matrix tests added by this change. Implementation history: #184 (slice 1, pair classifier), #214 (slice 2, graph builder), #216 (slice 3, HTTP endpoint).
**CI:** the final head of this change's PR carries its own Veritas Atlas CI run (see the PR). Local results are in the PR description.
**Authority:** per PRODUCT.md section 6 decision 2 this record is authoritative only once merged after independent non-author review. Authored by Claude; a non-author reviewer must gate it.

Production code: `apps/api/VeritasAtlas.Domain/Provenance/ClaimRelationClassifier.cs` (pure pair classifier, stable reason codes in `ClaimRelationReasons`), `apps/api/VeritasAtlas.Domain/Provenance/ClaimRelationGraph.cs` (graph builder, node status precedence, fail-closed input checks, `MaxClaims` = 200), `apps/api/VeritasAtlas.Api/Controllers/TenantClaimRelationGraphController.cs` (`POST api/v1/tenant-claims/relation-graph`, tenant from the token only, exactly one workflow role, bounded control-free fields). All tests below are in `tests/VeritasAtlas.Api.Tests/`; they are pure or in-memory HTTP tests (no PostgreSQL dependency).

## Traceability: required test category -> test evidence

| Required category | Test evidence |
|---|---|
| Deterministic minimal pairs (exact relation and reason code per pair, both argument orders) | `ClaimRelationMinimalPairMatrixTests.cs` `EveryMinimalPairHasItsExactRelationAndReason_InBothArgumentOrders` (35 pairs, each one field away from an agreeing pair, including case/whitespace and NFKC full-width normalization of values and predicates); `ClassificationIsDeterministicAcrossRepeatedCalls`; graph level `ClaimRelationGraphTests.cs` `Output_IsIndependentOfInputOrder`; endpoint `TenantClaimRelationGraphEndpointTests.cs` `IgnoresACallerSuppliedTenantAndOutputIsIndependentOfInputOrder` |
| Entity collisions (same name, different resolved entity) | matrix rows "name collision, different values", "name collision, same value" (no false agreement either), "canonical keys are exact, no case folding"; `ClaimRelationClassifierTests.cs` `EntityCollision_SameName_DifferentKey_IsUnrelated`; `ClaimRelationGraphTests.cs` `EntityCollision_ProducesNoEdge_AndUnresolvedEntityIsNeverConflicting` |
| Negations | matrix rows "negation, same date" (conflict), "negation, later date supersedes", "negation, both dates missing" (unresolved), "negations of different values", "opposite polarity, different values", boolean-shaped "no value" rows; `ClaimRelationClassifierTests.cs` `Negation_SameValue_Conflicts`, `Negation_DifferentDates_IsSupersession_NotConflict_BothOrders`, `NegationOfDifferentValue_IsNotAContradiction`; `ClaimRelationGraphTests.cs` `BothNegatedDifferentValue_IsUnresolved_NotConflict` |
| Conflicting dates | matrix rows "value conflict, same date", "value change, later date supersedes", missing as-of on first, second and both sides (unresolved), "same value, different dates" and "same value, one date missing" (agreement, never supersession); `SupersessionNeedsStrictlyLaterDateAndOnlyEverNamesThePairsOwnClaims`; `ClaimRelationClassifierTests.cs` `SameAsOf_DifferentValue_Conflicts`, `DifferentDates_LaterSupersedes_RegardlessOfArgumentOrder`, `MissingDate_DifferentValue_IsUnresolved_NotConflict` |
| False positives | matrix rows "different subject", "different predicate" (conflicting values on one date still unrelated), "different subject beats unresolved entity"; `ClaimRelationClassifierTests.cs` `FalsePositives_DifferentSubjectOrPredicate_AreUnrelated` |
| Uncertainty (never promoted to a conflict) | matrix rows "entity key missing", "entity key empty", "entity key whitespace", missing as-of rows, "no value, negated undated"; `ClaimRelationClassifierTests.cs` `UnresolvedEntity_IsUnresolved`; `ClaimRelationGraphTests.cs` `EntityCollision_ProducesNoEdge_AndUnresolvedEntityIsNeverConflicting` |
| Clear attribution (claim id, evidence reference, source per side) | `ClaimRelationMinimalPairMatrixTests.cs` `AttributionFollowsEachArgumentAndSwapsWithArgumentOrder` (every matrix pair); `ClaimRelationClassifierTests.cs` `MinimalPair_SameValue_Agrees_WithAttribution`; `ClaimRelationGraphTests.cs` `Agreeing_Pair_HasAttributedEdge_AndAgreeingNodes` |

## Row-specific requirements beyond the categories

| Requirement | Test evidence |
|---|---|
| Graph shows agreeing, conflicting, superseded and unresolved status per claim with precedence Conflicted > Unresolved > Superseded > Agreeing > Isolated | `ClaimRelationGraphTests.cs` `Conflict_MarksBothConflicted_AndThirdAgreeingClaimStaysConflictedIfLinked`, `Supersession_KeepsOlderClaimVisible_AsSuperseded`, `Conflicted_TakesPrecedenceOverUnresolvedAndSuperseded`, `SingleClaim_IsIsolated` |
| Fail-closed inputs (cross-tenant, self comparison, null, empty, duplicate ids, blank ids, oversize) | `ClaimRelationClassifierTests.cs` `CrossTenant_AndSelfComparison_Throw`; `ClaimRelationMinimalPairMatrixTests.cs` `NullArgumentsAreRefused`; `ClaimRelationGraphTests.cs` `FailsClosed_OnEmptyMixedTenantDuplicateBlankIdNullAndOversize` |
| HTTP: authentication, tenant from the token only, exactly one workflow role, stable 400 code | `TenantClaimRelationGraphEndpointTests.cs` `RefusesAnonymousWrongTenantAndWrongRoleBeforeBuilding`, `RejectsInvalidBodiesWithAStableCode`, `IgnoresACallerSuppliedTenantAndOutputIsIndependentOfInputOrder`, `MapsAgreeingConflictingSupersededUnresolvedAndCollisionCasesEndToEnd` |

Mutation check (local, not committed): removing the whitespace-entity-key guard or the as-of ordering of the supersession direction in `ClaimRelationClassifier.cs` makes `EveryMinimalPairHasItsExactRelationAndReason_InBothArgumentOrders` fail.

## Residual gaps

1. Values are compared as normalized text (NFKC, case-folded, whitespace-collapsed); there is no numeric or unit canonicalization, so `5` and `5.0` are different values (not pinned by a test). A value-bearing claim compared with a value-less claim is `Unresolved` / `value_shape_mismatch` whatever the dates or polarity (#495): matrix rows "value vs no value, ..." and `ClaimRelationGraphTests.cs` `ValuePresentVersusValueAbsent_MarksBothUnresolved_NeverConflicted`.
2. The subject comparison runs before the entity key, so two claims with the same resolved entity key but differently written subjects (aliases) are `Unrelated`. Alias-aware entity linking belongs to VER-P1-04.
3. The graph is built from caller-supplied structured claims; no persisted-claim graph assembly is claimed here. Contradiction disclosure in composed answers belongs to VER-P0-15, confidence degradation on contradictions to VER-P0-14, and the analyst graph view and public-reader disclosure to VER-P0-17.
4. This record verifies VER-P0-13 only; no other row is claimed.
