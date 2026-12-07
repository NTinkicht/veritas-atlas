# Verification record: VER-P0-12

**Row:** PRODUCT.md section 3, VER-P0-12 (strict claim-to-evidence validation and citations; stale/unknown/superseded rejection for freshness-required current-state claims; policy-permitted historical evidence accepted with its true freshness state and as-of context; required tests: the entire `citation-integrity/v1` matrix, deterministic cached-CURRENT to expired-at-serving refusal, authoritative revision/policy readback, visible temporal context for historical exceptions).
**Verdict:** VERIFIED
**Evidence commit:** `bb75752` (main after #491) plus the two validator tests added by this change.
**CI:** the final head of this change's PR carries its own Veritas Atlas CI run (see the PR). Local results are in the PR description.
**Authority:** per PRODUCT.md section 6 decision 2 this record is authoritative only once merged after independent non-author review. Authored by Claude; a non-author reviewer must gate it.

Production code: `apps/api/VeritasAtlas.Application/Interfaces/IClaimEvidenceValidationService.cs` (stable codes), `apps/api/VeritasAtlas.Infrastructure/Services/EfClaimEvidenceValidationService.cs`, `apps/api/VeritasAtlas.Infrastructure/Services/EfEvidenceFreshnessService.cs` (pre-serve freshness gate), `apps/api/VeritasAtlas.Api/Controllers/TenantClaimEvidenceValidationController.cs` (`POST api/v1/tenant-claims/validate-evidence`), `TenantAnswerServeCheckController.cs` and `TenantAnswerReportComposeController.cs` (consumers of the validator at the server clock). Specification: `docs/architecture/CITATION_INTEGRITY_MATRIX.md`; fixtures `tests/fixtures/citation_integrity_vectors_v1.json` with `tests/test_citation_integrity_vectors.py`. Tests live in `tests/VeritasAtlas.Api.Tests/` and run against real PostgreSQL.

## Traceability: matrix case -> test evidence

| Matrix case (`citation-integrity/v1`) | Test evidence |
|---|---|
| Exact immutable evidence match, parser exact match | `ClaimEvidenceValidationTests.cs` `ExactVerifiedEvidenceIsValidAndReportsItsCurrentFreshness` |
| Evidence does not exist -> `EVIDENCE_NOT_FOUND` (unknown, malformed, unverified and other-tenant references are indistinguishable) | `UnknownMalformedUnverifiedAndOtherTenantReferencesAreIndistinguishableNotFound` |
| Stored digest differs -> `EVIDENCE_DIGEST_MISMATCH` | `StoredBytesThatNoLongerMatchTheDigestAreRejected` |
| Source re-fetched with changed bytes: old claim stays bound to the old reference, never silently substituted (new) | `ARefetchedSourceWithChangedBytesNeverSubstitutesTheNewReferenceForTheOldCitation`: same source entry, two verified retrievals with different bytes give different references; the old citation validates as itself, the new one as itself, a two-item claim reports both in order, and no retrieval row is added by validation |
| Parser drift -> `EVIDENCE_REFERENCE_PARSER_MISMATCH` (recorded parser used, never the deployed one) | `ParserDriftAgainstTheRecordedParserIsRejectedWhateverTheCurrentlyDeployedOneIs`; claim-level drift in `ClaimExtractionGoldenTests.cs` `ReparsingChangedSourceBytesNeverSatisfiesAnOlderClaim` |
| Multiple items: every item must validate | `EveryCitedItemMustValidateAndOneInvalidItemRejectsTheClaim` |
| No qualifying evidence -> `EVIDENCE_REQUIRED`; malformed requests refused before the database | `EvidenceRequiredWithNoCitationIsRejectedAndMalformedRequestsAreRefusedBeforeTheDatabase` |
| Provenance incomplete -> `PROVENANCE_INCOMPLETE` | `AnAttestationThatIsNoLongerAuthenticatedMakesProvenanceIncomplete` |
| Scope mismatch -> `EVIDENCE_SCOPE_MISMATCH` (positive control with own source) | `AScopePinnedToAnotherSourceIsRejectedAndTheOwnSourceIsAccepted` |
| Freshness required and stale -> `EVIDENCE_STALE`; unknown (no policy) -> `EVIDENCE_FRESHNESS_UNKNOWN` | `FreshnessIsEvaluatedAtValidationTimeAndStaleOrUnknownEvidenceIsRejected`; `ExistingEvidenceWhoseFreshnessCannotBeEvaluatedIsFreshnessUnknownNotNotFound` |
| Superseded (proven replacement) rejected for current claims; unproven replacement is not supersession (new) | `SupersededEvidenceIsRejectedForCurrentClaimsAndOnlyAnUnprovenReplacementStaysValid`: proven replacement gives `EVIDENCE_STALE` with state `Superseded`; the same evidence with an unproven replacement stays `Current` and valid; underlying classification in `EvidenceFreshnessServiceTests.cs` `ProvenReplacementIsSupersededAndUnprovenReplacementIsNot` |
| Historical policy-permitted non-current evidence is valid with its true state and as-of date retained; unlabeled non-current is rejected | `HistoricalEvidenceIsValidOnlyWithAnExplicitPolicyAndKeepsItsStateAndAsOfDate` (both flags needed; each single flag is rejected with `HistoricalAsOf` null); `SourceFreshnessTests.cs` `HistoricalEvidenceCarriesItsAsOfContextAndNeedsBothFlags` |
| Fixture vectors (9 cases) | `tests/test_citation_integrity_vectors.py` over `tests/fixtures/citation_integrity_vectors_v1.json` |

## Row-specific requirements beyond the matrix

| Requirement | Test evidence |
|---|---|
| Pre-serve freshness gate, not a cached CURRENT flag: evaluation uses the server clock at validation time | `EvidenceFreshnessServiceTests.cs` `VerifiedFreshEvidenceIsCurrentAndUsesTheServerClock`, `OlderThanThePolicyWindowIsStaleAndIneligible`, `MissingPolicyFailsClosedToUnknown`; `SourceFreshnessTests.cs` `ServiceTakesTheEvaluationInstantFromTheServerClockOnly` |
| Cached CURRENT at drafting, expired at serving -> refusal | `ClaimEvidenceValidationTests.cs` `FreshnessIsEvaluatedAtValidationTimeAndStaleOrUnknownEvidenceIsRejected` (same evidence valid at +30 min, `EVIDENCE_STALE` at +3 h); `SyntheticInvestigationFreshnessAcceptanceTests.cs` `EvidenceCurrentAtDraftTimeIsStaleBeforeServeAndTheGateFailsClosedWithoutNewEvidence` |
| Authoritative policy and revision readback (policy disappearing -> unknown; revision proof drives supersession) | policy: `...StaleOrUnknownEvidenceIsRejected` (`FixedPolicies(null)` gives `EVIDENCE_FRESHNESS_UNKNOWN`); revision: the new superseded test above and `EvidenceFreshnessServiceTests.cs` `FreshnessFollowsTheNewestVerifiedRetrievalOfIdenticalContent` |
| Historical answers visibly carry temporal context; unlabeled non-current answers blocked | `AnswerServeGateTests.cs` `HistoricalClaim_NonCurrent_RequiresAsOfDate`; `AnswerReportComposerTests.cs` `HistoricalClaim_DisclosesAsOfDateAndNonCurrentStatus`, `HistoricalClaimWithoutAsOf_BlocksEvenWithOnlyCurrentCitations`; `TenantAnswerServeCheckEndpointTests.cs` `HistoricalClaimsNeedAnAsOfDateAndUseTheHistoricalPolicyOnlyWithOne`, `HistoricalClaimWithAsOfDateStillBlocksWhenFreshnessValidationIsRejected`; `TenantAnswerReportComposeEndpointTests.cs` `HistoricalClaimWithoutAsOfIsBlockedEvenWithCurrentEvidence` |
| Negative API tests (auth, tenant, status mapping, no payload echo) | `ClaimEvidenceValidationTests.cs` `EndpointRequiresAuthenticationAndTenantAndMapsTheVerdictToStatusCodes`; `TenantAnswerServeCheckEndpointTests.cs` `RefusesAnonymousWrongTenantAndWrongRoleBeforeAnyValidation`, `BlocksStaleUnknownUnverifiedMissingAndUncitedClaims` |

## Residual gaps

1. The serve-check and report-compose endpoint tests use a stub validator; the real validator and real freshness service are proven separately in `ClaimEvidenceValidationTests.cs` and `SyntheticInvestigationFreshnessAcceptanceTests.cs`. A single endpoint-to-database test through the composed pipeline is not claimed.
2. Source revision proof (`ISourceRevisionEvidenceProvider`) is exercised through fixed providers; the production revision-status slice belongs to VER-P1-03.
3. Publication-time revalidation for public serving belongs to VER-P0-15 and VER-P0-16.
4. This record verifies VER-P0-12 only; no other row is claimed.
