# Verification record: VER-P1-05

**Row:** PRODUCT.md section 3, VER-P1-05 (searchable, citation-preserving export of drafts and approved reports, machine-readable and accessible document formats; required tests: reference retention, export tamper checks, safe HTML/PDF, access control, re-import reproducibility).
**Verdict:** NOT_VERIFIED. Reference retention, tamper checks, safe HTML and access control are covered by passing tests. Re-import reproducibility is only PARTIAL: export determinism and cross-format citation consistency are tested, but no test rebuilds a rendering from the exported JSON alone. No PDF format exists, so the "safe PDF" half of one required category cannot be verified. No row status is changed by this record.
**Evidence commit:** current `main` plus the reproducibility test added by this change.
**Authority:** per PRODUCT.md section 6 decision 2 this record is authoritative only once merged after independent non-author review. Authored by Claude; a non-author reviewer must gate it.

Production code: `apps/api/VeritasAtlas.Api/Controllers/PublicPublicationsController.cs` (`Export`, `ExportHtml`, `PublicPublicationExport`) and `apps/api/VeritasAtlas.Api/Controllers/TenantAnswerReportComposeController.cs` (draft/answer-report export).

## Traceability: required test category -> test evidence

"PG" tests run only when `VERITAS_TEST_POSTGRES` is set and must show 0 skipped.

| Required category | Test evidence |
|---|---|
| Reference retention | PG, `tests/VeritasAtlas.Api.Tests/PublicPublicationReaderEndpointTests.cs`: `ExportPreservesEveryCitationFieldAndCarriesAVerifiableDigest` (export citations are byte-equal to the anonymous reader's citations, source URI retained, exact top-level field allow-list, no tenant/storage/reviewer/digest leaks); `HtmlExportIsAccessibleEncodedAndCarriesAVerifiableDigest` (title, quote, source name, as-of date, conflict disclosure, link retained). Draft export: `tests/VeritasAtlas.Api.Tests/TenantAnswerReportComposeEndpointTests.cs` `ExportServesTheComposedReportWithAMatchingDigestAndTheSignedTenant`. |
| Export tamper checks | Same files: both public exports and the draft export carry `Content-Digest: sha-256=:<base64>:` and the tests recompute it over the received bytes. The JSON test adds a negative control: one flipped byte no longer matches the advertised digest. The digest is integrity evidence only, not a signature (see gap 2). |
| Safe HTML/PDF | HTML: `HtmlExportEncodesHostileCitationText` (script/img/attribute breakout in title, quote, source name and URI are encoded), `HtmlExportIsAccessibleEncodedAndCarriesAVerifiableDigest` (no `<script`/`<style`, lang, title, headings, article), `AssertHardenedHeaders` (no-store, nosniff, no-referrer, CSP `default-src 'none'; frame-ancestors 'none'`) on every export. PDF: not implemented (gap 1). |
| Access control | PG: `ExportOfAnyHiddenRevisionIsByteIdenticalToAnUnknownIdAndWithdrawalClosesIt` and `HtmlExportOfAnyHiddenRevisionIsByteIdenticalToAnUnknownIdAndWithdrawalClosesIt` (unpublished, restricted, superseded, expired, non-current, withdrawn and unknown ids answer identically with no digest header). Draft export: `ExportRefusesAnonymousWrongTenantAndWrongRoleBeforeAnyValidation` (anonymous, wrong tenant, wrong role refused before validation; analyst positive control) and `ExportRejectsInvalidBodiesBeforeAnyValidation`. |
| Re-import reproducibility (PARTIAL) | Added by this change, PG: `RepeatedExportsAreByteIdenticalAndTheReimportedJsonReproducesTheHtmlCitations`. Three JSON and three HTML exports of one revision are byte-identical with stable `Content-Digest` values (positive control: the JSON and HTML digests differ); the JSON export is parsed back and every citation title, quote, source name and source URI appears in the HTML rendering. Before this change reproducibility was not asserted anywhere. |

## Residual gaps

1. **No PDF format:** only JSON and HTML are produced, so "safe PDF" is not testable. Needs a product decision (PDF generation is out of scope of this record).
2. **Digest is unsigned:** `Content-Digest` is delivered with the body, so it detects transport corruption but not an attacker who rewrites both. A detached signature is not implemented and not claimed.
3. **Round-trip from the exported document alone:** no importer or renderer consumes the exported JSON, so a rebuild without the original database is not exercised; the test checks consistency between two endpoints only.
4. **Draft export reproducibility (closed by #549):** `TenantAnswerReportComposeEndpointTests.RepeatedDraftExportIsByteIdenticalAndAChangedClaimChangesTheDigest` issues the same draft export twice and asserts byte-identical bodies and identical `Content-Digest`; a one-word claim change (negative control) changes both. The validator is stubbed, so this proves the exporter's determinism, not the database path (the published export's re-import test covers that).
4. **Mutation proof:** the added test was run green only; it was not run against a deliberately non-deterministic exporter.
5. **Frontend:** export-link UI tests were not re-run or audited for this record.
6. This record covers VER-P1-05 only; no other row is claimed.

## Commands run

`dotnet build -c Release VeritasAtlas.slnx`; `dotnet test -c Release --no-build VeritasAtlas.slnx --filter FullyQualifiedName~PublicPublicationReader` with `VERITAS_TEST_POSTGRES` set: Passed 11, Failed 0, Skipped 0. Full suite (`dotnet test -c Release VeritasAtlas.slnx`, PG set): Passed 1217, Failed 0, Skipped 0.
