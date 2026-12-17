# Account eligibility during token refresh

## Behavior

Session renewal uses the same ASP.NET Identity sign-in eligibility rules as login:
`SignInManager.CanSignInAsync` and `UserManager.IsLockedOutAsync`. A locked or
otherwise ineligible account cannot receive a successful refresh response.
Configured account/email confirmation requirements apply to refresh as well.

An eligibility failure revokes the presented refresh token and its replacement
chain. The existing controller returns HTTP 400 with no tokens and deletes the
Secure, HttpOnly refresh cookie. The response contract is unchanged.

Successful administrative lock and deactivation revoke every unrevoked refresh
token belonging to the target account, including independent browser sessions.
Replacement links and hashed storage are preserved. Unlock and email confirmation
do not reactivate revoked tokens; the user must log in again. Lock, deactivation,
a role change and "require password change" also rotate the account security stamp,
which invalidates existing access JWTs; a role change therefore requires a fresh
sign-in. A password change revokes every other refresh family of the account and
continues only the caller's presented session (see
[atomic refresh rotation](atomic-refresh-rotation.md#family-bounds-security-stamp-binding-and-password-change)).

## Concurrent issuance and account updates

The application checks eligibility before generating tokens. Persistence checks it
again using a fresh user read while holding a PostgreSQL user-row lock inside a
short transaction. Identity account updates contend on the same row:

- If the account update commits first, the insertion is refused.
- If issuance commits first, administrative lock/deactivation subsequently revokes
  its stored refresh token before reporting success.

The persistence operation uses the existing EF execution strategy. The token's
client-generated ID identifies a previously committed insert if the commit result
was uncertain. No schema change or new distributed/session store is required.
The non-relational test provider checks eligibility without claiming PostgreSQL
concurrency guarantees.

## Regression coverage

`RefreshEligibilityHttpTests` uses the production Application/Infrastructure DI
registrations, ASP.NET Identity stores and password checks, actual authentication
and admin controllers, bearer validation, and TestServer HTTP requests against a
disposable, migrated PostgreSQL database. Only external mail/payment delivery is
disabled; Identity, token persistence and authorization are not mocked.

The suite covers administrative lock for Customer/Admin, multiple session
families, unlock, deactivation, password-failure lockout, configured confirmation
requirements, cookie deletion, role boundaries, logout, rotated-token replay, and
both orderings of concurrent token insertion/admin lock. Deterministic database
interceptor barriers coordinate the concurrency tests without timing sleeps.
Existing demo JWT/session isolation tests remain mandatory.

The test-only commit `f75b53e82dd0d2264e57b0fd1457dd990632e177` reproduces the
original behavior on the unchanged application baseline: successful login and
administrative lock are followed by an unexpected HTTP 200 refresh response.
The [pre-fix PostgreSQL 17 CI job](https://github.com/unrealbg/BlazorShop/actions/runs/41212712402/job/124570882999)
records the expected HTTP 400 versus actual HTTP 200 assertion failure. This is an
executed Identity/HTTP/database reproduction, not a mocked eligibility test.

Run the focused integration suite with Docker available:

```text
dotnet test BlazorShop.Tests/BlazorShop.Tests.csproj -c Release --filter FullyQualifiedName~RefreshEligibilityHttpTests
```

The main CI runs it on PostgreSQL 17. The PostgreSQL 16 job also includes the suite
alongside its existing archive regressions. Full CI still requires both consecutive
27-scenario Playwright executions and the existing security/build/container gates.

## Access JWT invalidation

The original lockout change did not revoke issued access JWTs. Since the owner
decision of 2026-12-17, bearer validation checks every access JWT against the
account's current security stamp, lockout and (when required) email confirmation,
using a 30-second per-instance cache keyed by demo session and user. Administrative
lock, deactivation, role change and "require password change" rotate the stamp and
evict the cache entry, so existing access JWTs are rejected immediately on that
instance and within 30 seconds elsewhere. Unlock evicts the entry so a fresh sign-in
works at once. Identity's own failed-password lockout does not rotate the stamp; its
lockout is enforced from the cached state within the same 30 seconds. Access JWTs
expire after `Runtime:Security:AccessTokenLifetimeMinutes` (default 15). See
[atomic refresh rotation](atomic-refresh-rotation.md#access-jwt-lifetime-and-immediate-invalidation).

## Required password change

An administrator's "require password change" sets `RequirePasswordChange`, rotates the
security stamp and revokes every session. At login the flag is checked only after the
password was verified for a sign-in-eligible account (not locked out, confirmed when
required). A wrong password, a locked-out or an unconfirmed account receives the normal
response, so the flag is never disclosed. A flagged account receives HTTP 400 with
`requiresPasswordChange: true` and a `passwordChangeTicket`, and no access token, refresh
token or cookie.

The ticket is a purpose-bound, time-limited Data Protection payload
(`BlazorShop.Authentication.RequiredPasswordChange.v1`, 10 minutes) that binds the user id,
the security-stamp hash at issuance and the demo scope. It is never logged and the Web
client keeps it only in component memory. `POST /api/authentication/required-password-change`
(anonymous, `AuthApi` rate limit, `no-store`) accepts the ticket with the current and new
passwords. Under the account lock, in one transaction, it re-checks the flag, eligibility
and stamp binding, changes the password (rotating the stamp), clears the flag and revokes
every refresh token; it then evicts the validation cache and issues no session. Because the
stamp rotates, a ticket works once. An expired, tampered, foreign-scope or stale ticket and a
wrong current password all receive the same HTTP 400 and change nothing.

Data Protection keys use the host default: in the production container that is
`/root/.aspnet/DataProtection-Keys`, mounted from the `blazorshop-data-protection-keys`
volume (`compose.production.yml`), so outstanding tickets survive a restart. Keys are not
encrypted at rest by the application.

## Framework references

- [Identity sign-in eligibility](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.identity.signinmanager-1.cansigninasync?view=aspnetcore-10.0)
- [Identity lockout check](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.identity.usermanager-1.islockedoutasync?view=aspnetcore-10.0)
- [ASP.NET Core integration tests](https://learn.microsoft.com/en-us/aspnet/core/test/integration-tests?view=aspnetcore-10.0)
