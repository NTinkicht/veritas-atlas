# Verification record: VER-P0-09

**Row:** PRODUCT.md section 3, VER-P0-09 (search and filter indexed verified public-source records by source, subject, jurisdiction, dates, type, provenance and dynamically evaluated freshness; every request computes a trusted `evaluated_at` and classifies candidates under the exact registry policy/revision before any freshness filter; a CURRENT filter returns only re-evaluated CURRENT; raw or unverified evidence never appears as a verified result).
**Verdict:** VERIFIED
**Evidence commit:** `6a1ce60` (main after #485) plus the production-service tests added by this change (#486).
**CI:** the final head of the #486 PR carries its own Veritas Atlas CI run (see the PR). Local results are in the PR description.
**Authority:** per PRODUCT.md section 6 decision 2 this record is authoritative only once merged after independent non-author review. Authored by Claude; a non-author reviewer must gate it.

Contract: `docs/architecture/SOURCE_FRESHNESS_CONTRACT.md`. Production search: `apps/api/VeritasAtlas.Infrastructure/Services/EfEvidenceSearchService.cs`, which calls the server-clock service `apps/api/VeritasAtlas.Infrastructure/Services/EfEvidenceFreshnessService.cs` once per request. Pure evaluator: `apps/api/VeritasAtlas.Domain/Provenance/SourceFreshness.cs`. Analyst UI: `apps/web/veritas-atlas-web/src/components/EvidenceSearchView.tsx`.

## Traceability: required evidence -> test evidence

| Required evidence | Test evidence |
|---|---|
| Real API, search service and PostgreSQL index | `tests/VeritasAtlas.Api.Tests/EvidenceSearchTests.cs` (all database tests run against PostgreSQL when `VERITAS_TEST_POSTGRES` is set; CI sets it and reports 0 skipped) |
| Raw/unverified evidence never returned; tenant isolation | `EvidenceSearchTests.cs` `OnlyVerifiedEvidenceOfTheCallersTenantIsSearchable` (parsed-but-unverified hidden, other tenant sees nothing); `EndpointRequiresAuthenticationAndAValidTenantAndReadsOnlyTheClaim` |
| Filters: source, subject, jurisdiction, dates, type, provenance | `EvidenceSearchTests.cs` `FiltersNarrowResultsByJurisdictionTypeSourceAndDate`, `ProvenanceFiltersMatchTheStoredParserIdentityExactly`, `SubjectFilterMustMatchTheSameVerifiedChunkAsTheQuery` |
| Freshness computed per request before the CURRENT filter; indexed history never substitutes | `EvidenceSearchTests.cs` `FreshnessIsReEvaluatedOnEveryRequestBeforeTheCurrentFilter` (CURRENT at 30 minutes, same record absent from CURRENT and labelled STALE and ineligible at 3 hours; no policy gives UNKNOWN) |
| Fake clock: age equal to max age is CURRENT inclusive; max plus one second leaves CURRENT, labelled STALE, never eligible; each request carries its own `evaluated_at` | `EvidenceSearchTests.cs` `MaxAgeIsInclusiveAndOneSecondLaterTheCandidateLeavesCurrentResultsAndLaterPages` |
| New pagination request re-evaluates (a cursor issued before the boundary serves no stale hit) | same test, plus `PolicyVersionAndRevisionChangesApplyToTheVeryNextPageAndRequest` (older cursor reused after a policy change and after a proven replacement) |
| Policy version change while a query exists; drift between registry and asserted policy; missing policy | `EvidenceSearchTests.cs` `PolicyVersionAndRevisionChangesApplyToTheVeryNextPageAndRequest` (v2 with a 60 s window empties the next CURRENT page and labels all three hits STALE; registry v3 against asserted v1 gives UNKNOWN; a withdrawn policy gives UNKNOWN; positive controls before each change prove the hits were CURRENT) |
| Update revision mid-pagination | same test: an unauthenticated replacement claim keeps the hit CURRENT (positive control), a proven and authority-verified replacement removes it from the next CURRENT page and the unfiltered search labels every hit SUPERSEDED and ineligible |
| Source-specific max age | `EvidenceSearchTests.cs` `EachSourceUsesItsOwnMaxAgeInOneSearch` (600 s versus 86400 s policy, one hour later: only the long-window source is CURRENT); pure vectors in `tests/fixtures/source_freshness_vectors_v1.json` |
| Missing `evaluated_at`, source outage | `tests/VeritasAtlas.Api.Tests/SourceFreshnessTests.cs` `MissingOrUnparseableEvaluationInstantIsUnknown`; `EvidenceFreshnessServiceTests.cs` `MissingPolicyFailsClosedToUnknown`; outage is covered by residual gap 3 |
| Empty, high-volume, stable pagination; tamper and cross-scope cursors | `EvidenceSearchTests.cs` `HighVolumePagingVisitsEveryVerifiedRecordExactlyOnce` (30 records, 7 per page, 5 pages, no gap or duplicate, unverified record never listed), `CursorPagingIsStableAndTamperedOrForeignCursorsAreRefused` (cursor bound to tenant and exact filter set), empty result in `OnlyVerifiedEvidenceOfTheCallersTenantIsSearchable` |
| Unsafe queries and invalid parameters | `EvidenceSearchTests.cs` `MalformedRequestsAreRefusedBeforeTheDatabaseIsTouched`, `HostileQueryStringsAreHarmlessTextAndNeverBreakTheStore`, `EndpointRejectsInvalidParametersWithoutSearching` |
| Stale index label, no falsely CURRENT badge (API wire and UI) | `EvidenceSearchTests.cs` `ResponseWireShapeMatchesTheAnalystUiContract`; `apps/web/veritas-atlas-web/src/components/EvidenceSearchView.test.tsx` ("styles only CURRENT + eligible as current", "shows the label, as-of date and caution style next to every result"); `apps/web/veritas-atlas-web/src/components/AppSurface.test.tsx` |
| Pure query-time filter/facet/page/cache projection (`source-freshness-query-v1`) | `tests/test_source_freshness_query_vectors.py` run against `tests/fixtures/source_freshness_query_vectors_v1.json` (10 vectors, run in CI); mirrored by `SourceFreshnessTests.cs` `EveryQueryProjectionVectorMatchesTheReferenceVerifier`. These vectors alone do not qualify the row; the production tests above do |

## Residual gaps

1. The production search returns hits and a cursor only: no totals, facets or result cache exist, so cached facet/count/expired-cache behavior is proven on the contract vectors, not on a production surface (nothing to cache means nothing can serve a stale cached value).
2. UI integration is component-level (Vitest over the typed wire contract); the Playwright suite exercises the reader and viewport/accessibility paths, not a live search against the API.
3. "Source outage" has no live revalidation fetch to fail: freshness derives from stored verified retrievals, so an outage ages evidence to STALE, which the max-age tests cover.
4. In production the policy resolver and revision provider are the fail-closed defaults, so search labels freshness UNKNOWN until a registry supplies policy and proof; tests inject explicit providers as the positive control.
5. This record verifies VER-P0-09 only; no other row is claimed.
