# Verification record: VER-P0-02

**Row:** PRODUCT.md section 3, VER-P0-02 (authenticated session/login, logout, secure JWT/secret management, role permissions, bootstrap credentials only under controlled staging).
**Verdict:** VERIFIED
**Evidence commit:** `be35486` (main after #469) plus the tests added by #470; commit range of the row's work: `f7a5a76`..`862485e` (`f7a5a76`, `7af7dba`, `c6ccebc`, `862485e`) and the login tests in this change.
**CI:** Veritas Atlas CI check run 146073914318 (Backend build, tests and dependency audit) on `be35486`, success. The head of the #470 PR carries its own run; see the PR body for local counts.
**Authority:** per PRODUCT.md section 6 decision 2 this record is authoritative only once merged after independent non-author review. Authored by Claude; a non-author reviewer must gate it.

## Traceability: test column -> test evidence

| Test column item | Contract / code | Test evidence |
|---|---|---|
| Login issues a session, bootstrap credentials only under controlled staging | `docs/FIRST_RENDER_STAGING_DEPLOYMENT.md`; `apps/api/VeritasAtlas.Api/Infrastructure/Auth/ProductionBootstrapAuthenticator.cs` | `tests/VeritasAtlas.Api.Tests/ProductionBootstrapAuthenticatorTests.cs` (fails closed without or with a weak secret); `tests/VeritasAtlas.Api.Tests/LoginPipelineTests.cs` (bootstrap login over HTTP yields a token that `/auth/me` accepts) |
| Dev account disabled outside Development | `apps/api/VeritasAtlas.Api/Controllers/AuthController.cs` | `tests/VeritasAtlas.Api.Tests/LoginBruteForceTests.cs` (unit); `tests/VeritasAtlas.Api.Tests/LoginPipelineTests.cs` (every dev fixture account refused over HTTP in Production); `tests/VeritasAtlas.Api.Tests/AuthDiagnosticsEnvironmentGateTests.cs` (diagnostics endpoints 404 outside Development) |
| Expired / tampered token | `apps/api/VeritasAtlas.Api/Infrastructure/Auth/JwtTokenService.cs` | `tests/VeritasAtlas.Api.Tests/JwtSessionSecurityTests.cs` (expiry, signature, issuer, audience, alg none, other HMAC alg); `tests/VeritasAtlas.Api.Tests/AuthMePipelineTests.cs` (same vectors through the HTTP pipeline answer 401) |
| Secure JWT/secret management | `apps/api/VeritasAtlas.Api/Infrastructure/Auth/RuntimeSecurity.cs` | `tests/VeritasAtlas.Api.Tests/JwtSessionSecurityTests.cs` (secret under 32 bytes, development secret outside Development, invalid lifetime all fail closed); `tests/VeritasAtlas.Api.Tests/RuntimeSecurityTests.cs` (Production without secret fails closed, CORS defaults) |
| Logout / server-side revocation | `apps/api/VeritasAtlas.Api/Infrastructure/Auth/AccessTokenRevocation.cs` | `tests/VeritasAtlas.Api.Tests/AccessTokenRevocationTests.cs` (replay rejected on every protected endpoint, other sessions and users unaffected, request-supplied identifier ignored, revocation store outage fails closed, only a verifier is stored) |
| Brute force / rate limits | `apps/api/VeritasAtlas.Api/Infrastructure/Auth/LoginThrottling.cs` | `tests/VeritasAtlas.Api.Tests/LoginBruteForceTests.cs` (lockout, window expiry, concurrency, memory cap, enumeration oracle); `tests/VeritasAtlas.Api.Tests/LoginPipelineTests.cs` (lockout answers 429 `login_temporarily_locked` even for the right password; per-client limiter answers 429 after the permit). Mutation check: removing the rate-limit attribute, the lockout reservation or the environment gate each fails these tests |
| Operator/analyst/reviewer/admin permissions, deny by default | `docs/architecture/AUTHORIZATION_MATRIX.md` | `tests/VeritasAtlas.Api.Tests/AuthorizationMatrixTests.cs`, `tests/VeritasAtlas.Api.Tests/UnknownRoleGateTests.cs`, `tests/VeritasAtlas.Api.Tests/DefaultAuthenticatedEndpointTests.cs` |
| IDOR | `docs/architecture/AUTHORIZATION_MATRIX.md` (Tenant scope) | Logout cannot revoke another user's token (`AccessTokenRevocationTests.cs`); tenant-scoped object access is verified under VER-P0-01 (`tests/VeritasAtlas.Api.Tests/TenantSourceRegistryTests.cs`, `tests/VeritasAtlas.Api.Tests/TenantPublicationRevisionEndpointTests.cs`) |

## Residual gaps

1. Lockout and limiter state is in process memory: it resets on restart and is not shared across instances. Acceptable for the single-instance staging in the runbook; a multi-instance deployment needs a shared store (VER-P0-19 / VER-P1-08).
2. The limiter partitions by the connection's remote address; behind a proxy this depends on forwarded-header configuration, which is a deployment concern verified under VER-P0-19, not here.
3. Real staging smoke of login is not run by CI (the staging smoke job is skipped without a staging URL).
4. This record verifies VER-P0-02 only; no other row is claimed.
