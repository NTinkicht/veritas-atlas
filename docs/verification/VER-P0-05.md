# Verification record: VER-P0-05

**Row:** PRODUCT.md section 3, VER-P0-05 (pure deterministic final-authoritative-URI normalization, authority/classification-proof validation and canonical `ev1:` reference derivation function and test vectors under RFC 8785, with parser name and version supplied as explicit inputs; no live retrieval or verified-reference persistence is claimed).
**Verdict:** VERIFIED
**Evidence commit:** `9939488` (main after #473) plus the tests added by this change (#475); commit range of the row's work: `8372d8c`, `ed2f49c`, `229137e`, `274b393`.
**CI:** Veritas Atlas CI check run 146104253289 (Backend build, tests and dependency audit) on `9939488`, success; the final head of the #475 PR carries its own run (see the PR). Local run on the final head: `dotnet test --filter EvidenceProvenanceVectorTests` 34 passed, 0 failed, 0 skipped; `python3 tests/test_evidence_provenance_vectors.py` prints "PASS (25 cases)".
**Authority:** per PRODUCT.md section 6 decision 2 this record is authoritative only once merged after independent non-author review. Authored by Claude; a non-author reviewer must gate it.

## Traceability: required evidence -> test evidence

| Required evidence | Contract / code | Test evidence |
|---|---|---|
| JCS RFC 8785 serialization of the identity object | `docs/EVIDENCE_PROVENANCE_CONTRACT.md`; `apps/api/VeritasAtlas.Domain/Provenance/EvidenceProvenance.cs` (`DeriveEvidenceRef`) | `tests/VeritasAtlas.Api.Tests/EvidenceProvenanceVectorTests.cs` `DerivationHashesTheRfc8785SerializationOfTheIdentityObject` (independent expected bytes: member order, quote, newline and U+001F escaping, non-ASCII kept); `EveryCheckedInVectorMatchesTheReferenceVerifier` against `tests/fixtures/evidence_provenance_v1.json`, which the offline reference `tests/test_evidence_provenance_vectors.py` also runs (25 cases) |
| Pinned IDNA, percent and query rules | same | `NormalizesEquivalentSpellings` (IPv6 compression and default port, dot-segments, percent-case and unreserved decoding, query preserved); `RejectsUnprovableOrUnsafeUris` (`unsupported_idna_profile` for a non-ASCII host, malformed port, host, scheme and escape); `RejectsEveryC0DelAndC1ControlCharacterInEveryUriPart`; fixture cases `accept-default-port-percent-unreserved-query-order`, `reject-unicode-host-pinned-idna-unprovable`, `reject-malformed-percent-escape` |
| Final redirect URI is the identity | same | `EveryIdentityMemberChangesTheReference` (a different final URI changes `ev1:`; an equivalent spelling of the same URI keeps it, positive control) |
| Source-native ID | same | `EveryIdentityMemberChangesTheReference` (record id change); `MissingClassificationOrIdentityInputIsRefusedForItsReason` (`missing_record_id`) |
| SHA256 changes | same | `EveryIdentityMemberChangesTheReference`; fixture pair `digest-drift`; `invalid_sha256` cases including trailing newline (`reject-invalid-content-digest`, `reject-content-digest-trailing-newline`); `content_digest_unverified` (`reject-unverified-content-digest`) |
| Parser name and version changes | same | `ParserVersionChangesTheReference`; `EveryIdentityMemberChangesTheReference` (parser name and version); fixture pair `parser-drift`; `reject-parser-version-missing`; `missing_parser_name` in `MissingClassificationOrIdentityInputIsRefusedForItsReason` |
| Invalid classification proof | same | fixture `reject-untrusted-classification`; `MissingClassificationOrIdentityInputIsRefusedForItsReason` (`missing_jurisdiction`, `missing_source_type`, `missing_classification_proof`, each refused for its own reason while the unmodified envelope is accepted) |
| Secret-bearing URI | same | `RejectsUnprovableOrUnsafeUris` (`secret_bearing_query`, `source_uri_userinfo_forbidden`); fixture `reject-secret-bearing-query`, `reject-userinfo` |
| Forged or drifted reference refused | same | fixture `reject-evidence-ref-mismatch` (`evidence_ref_mismatch`) |
| No live retrieval claimed | same | the Domain project references no other project and no HTTP client; `TheDomainProvenanceAssemblyReferencesNoHttpStack` pins that; persistence of a verified `ev1:` is VER-P0-07 and raw retrievals carry none (`RawRetrievalEligibilityTests.cs`, `TenantRetrievalAttestationSchemaTests.cs`, recorded in `docs/verification/VER-P0-03.md`) |

## Residual gaps

1. The IDNA profile is deliberately unproven: any non-ASCII host is refused (`unsupported_idna_profile`) rather than mapped, so internationalized hosts cannot be registered until a pinned table is added. This is fail-closed and consistent with the row, which pins rules and refuses what cannot be proven.
2. Cross-implementation agreement is proven on the checked-in vectors only (.NET and the Python reference); no third implementation exists.
3. The first live `ev1:` reference over parsed bytes is VER-P0-07, not claimed here.
4. This record verifies VER-P0-05 only; no other row is claimed.
