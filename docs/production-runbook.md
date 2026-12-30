# Production Runbook

## Purpose

Use this runbook together with `docs/production.appsettings.example.json` when promoting BlazorShop to a real production environment.

BlazorShop now has three deployable surfaces with different configuration ownership:

- API: auth, email, payments, uploads, JWT, CORS, cookie policy, and internal business APIs
- Storefront: the SSR public shopping site, public canonical/discovery origin, and storefront-to-account handoff URLs
- Web: the authenticated account/admin Blazor WebAssembly client

Use [docs/production.appsettings.example.json](production.appsettings.example.json) as the API example and [docs/storefront.production.appsettings.example.json](storefront.production.appsettings.example.json) as the standalone storefront example.

## Replace the placeholders

- `https://shop.example.com`: the public storefront origin.
- `https://account.shop.example.com`: the authenticated Web client origin used for confirmation links, password-reset links, Stripe success/cancel redirects, and storefront handoff targets.
- `https://api.shop.example.com`: the public API origin used for JWT issuer and audience if you keep origin-based token settings.
- `10.0.0.10`: the exact IP of the reverse proxy or ingress hop directly in front of the API.
- `<set-in-secret-store-or-env>`: values that must come from a secret manager or environment variables, never from source control.

If you deploy the storefront and authenticated client under the same origin with path-based routing, set both public URLs to that same origin. If you split them by subdomain, keep the storefront and client-app URLs distinct and configure them explicitly.

## Forwarded Headers Profiles

### No reverse proxy in front of the API

Use this when the app receives the real client connection directly.

```json
"ForwardedHeaders": {
  "Enabled": false,
  "KnownProxies": [],
  "KnownNetworks": [],
  "ForwardLimit": 1
}
```

### Single reverse proxy or ingress hop

Use this when one trusted proxy sits directly in front of the API.

```json
"ForwardedHeaders": {
  "Enabled": true,
  "KnownProxies": [
    "10.0.0.10"
  ],
  "KnownNetworks": [],
  "ForwardLimit": 1
}
```

### Proxy subnet or load balancer network

Use this when the last trusted hop can come from a small internal CIDR range.

```json
"ForwardedHeaders": {
  "Enabled": true,
  "KnownProxies": [],
  "KnownNetworks": [
    "10.0.0.0/24"
  ],
  "ForwardLimit": 1
}
```

Do not trust broad public ranges. Only trust the exact proxy IPs or CIDR blocks you own.

## Environment Variable Mapping

Use these names if your platform injects configuration via environment variables instead of an appsettings file.

```text
ConnectionStrings__DefaultConnection=Host=db.internal;Port=5432;Database=blazorshop;Username=blazorshop;Password=<secret>
Jwt__Key=<secret>
Jwt__Issuer=https://api.shop.example.com
Jwt__Audience=https://api.shop.example.com
ClientApp__BaseUrl=https://account.shop.example.com
Identity__RequireConfirmedAccount=true
Identity__RequireConfirmedEmail=true
Stripe__Enabled=false
Stripe__SecretKey=<secret>
Stripe__WebhookSecret=<secret>
Stripe__CheckoutSessionLifetimeMinutes=35
StripeCheckoutSweeper__Enabled=true
StripeCheckoutSweeper__PollSeconds=60
StripeCheckoutSweeper__BatchSize=20
StripeCheckoutSweeper__GraceMinutes=10
Commerce__Currency=EUR
Commerce__MaxQuantityPerLine=20
Commerce__MaxLinesPerCheckout=50
Commerce__MaxOpenStripeCheckoutsPerUser=3
EmailSettings__Enabled=true
EmailSettings__From=shop@example.com
EmailSettings__DisplayName=BlazorShop
EmailSettings__SmtpServer=smtp.example.com
EmailSettings__Port=587
EmailSettings__UseSsl=true
EmailSettings__Username=<secret>
EmailSettings__Password=<secret>
AdminBootstrap__Email=admin@example.com
AdminBootstrap__Password=<one-time-secret>
AdminBootstrap__FullName=Initial Administrator
Runtime__Cors__AllowedOrigins__0=https://account.shop.example.com
Runtime__ForwardedHeaders__Enabled=true
Runtime__ForwardedHeaders__KnownProxies__0=10.0.0.10
Runtime__ForwardedHeaders__ForwardLimit=1
Runtime__Health__ExposeInProduction=false
Runtime__Health__ReadyPath=/health
Runtime__Health__LivePath=/alive
Runtime__Security__EnableHsts=true
Runtime__Security__EnableHttpsRedirection=true
Runtime__Security__RefreshTokenCookieName=__Host-blazorshop-refresh
Runtime__Security__RefreshTokenCookieSameSite=Strict
Runtime__Security__RefreshTokenLifetimeDays=14
Runtime__Security__RefreshTokenFamilyLifetimeDays=30
Runtime__Security__AccessTokenLifetimeMinutes=15
Runtime__RateLimiting__Enabled=true
Runtime__RateLimiting__PermitLimit=60
Runtime__RateLimiting__WindowSeconds=60
Runtime__RateLimiting__QueueLimit=0
Runtime__RateLimiting__Auth__PermitLimit=5
Runtime__RateLimiting__Auth__WindowSeconds=60
Runtime__RateLimiting__Auth__QueueLimit=0
Runtime__RateLimiting__User__Checkout__PermitLimit=10
Runtime__RateLimiting__User__Checkout__WindowSeconds=60
Runtime__RateLimiting__User__Credential__PermitLimit=5
Runtime__RateLimiting__User__Credential__WindowSeconds=60
Runtime__RateLimiting__User__Upload__PermitLimit=20
Runtime__RateLimiting__User__Upload__WindowSeconds=60
Runtime__RateLimiting__Storefront__HostName=storefront
Runtime__RateLimiting__Storefront__PermitLimit=300
Runtime__RateLimiting__Storefront__WindowSeconds=60
```

Standalone storefront hosts have a separate runtime contract:

```text
Api__BaseUrl=https://api.shop.example.com/api/
ClientApp__BaseUrl=https://account.shop.example.com
PublicUrl__BaseUrl=https://shop.example.com
```

Outside `Development`, the storefront now fails startup unless:

- `Api:BaseUrl` is configured as an absolute URL, or Aspire service discovery provides `Services:apiservice:*`
- `ClientApp:BaseUrl` is configured as an absolute URL, or Aspire service discovery provides `Services:adminclient:*`
- `PublicUrl:BaseUrl` is configured as an absolute URL

Email delivery is enabled by default. Account confirmation and newsletter flows depend on a working SMTP sender configuration. Outside `Development`, the API fails startup when email is enabled and `EmailSettings:From`, `SmtpServer`, `Username`, or `Password` are blank or still placeholder values.

For an initial deployment that intentionally has no outbound mail, set `EmailSettings:Enabled=false` and also set `Identity:RequireConfirmedAccount=false` and `Identity:RequireConfirmedEmail=false`. Disabled delivery is logged and messages are skipped. Re-enable confirmation requirements when SMTP is configured.

If you deploy with an appsettings override file instead of environment variables, treat these email keys as required in production whenever `EmailSettings:Enabled` is `true`:

- `EmailSettings:From`
- `EmailSettings:SmtpServer`
- `EmailSettings:Username`
- `EmailSettings:Password`
- `EmailSettings:Port` must be a valid TCP port

`EmailSettings:DisplayName` is optional.

## Auth and Email Production Notes

- Production auth assumes `Identity:RequireConfirmedAccount=true` and `Identity:RequireConfirmedEmail=true` unless you intentionally override both.
- Confirmation emails and password-reset style links depend on `ClientApp:BaseUrl` because they link back into the authenticated Web client, not the SSR storefront.
- Stripe success and cancel URLs also depend on `ClientApp:BaseUrl`; do not point that value at the public storefront domain unless the authenticated client is actually hosted there.
- Refresh-token cookies remain `HttpOnly` and `Secure`. `SameSite=Strict` is correct for the standard `shop.example.com` / `account.shop.example.com` / `api.shop.example.com` model because those subdomains are cross-origin but still same-site.
- With email confirmation required, registration commits the user and the confirmation outbox entry together. A background worker attempts SMTP delivery and records retries and dead letters. An unconfirmed user cannot sign in. Check the outbox and SMTP diagnostics when registration succeeds and the confirmation email is delayed.

## Web Runtime Config

The WebAssembly client now keeps its checked-in production `wwwroot/appsettings.json` empty. That prevents a published production build from silently falling back to `https://localhost:7094/api/` when it is deployed away from the local dev topology.

- Standard container deployment: leave the file empty and use the built-in same-origin `/api/` proxy from the Web nginx container.
- Split-origin static deployment: provide a deployment-specific `wwwroot/appsettings.json` with `Api:DirectBaseUrl` pointing at the real API base URL before publishing the client.
- Local development still uses `wwwroot/appsettings.Development.json` for the localhost direct API fallback.

## Edge TLS and HSTS Ownership

The repository's standard container stack is designed around a public HTTPS edge and private HTTP container-to-container hops.

- Terminate TLS at the public ingress, load balancer, reverse proxy, or CDN that faces the Internet.
- Emit HSTS only on public HTTPS responses, and only from one layer per host:
  - The Storefront sends `Strict-Transport-Security: max-age=31536000` itself, without `includeSubDomains` or `preload`. It does so outside Development, when a trusted proxy (loopback or `ForwardedHeaders:KnownProxies`) reports `X-Forwarded-Proto: https`, and never for `localhost`, `127.0.0.1` or `[::1]`. Do not add HSTS for the Storefront host at the edge as well.
  - The bundled Web container sends no HSTS. For its host, HSTS stays a separate setting of the edge.
  - Browsers remember HSTS for a year. Rolling back the Storefront image stops the header but does not clear it from browsers that already saw it.
- Keep the refresh-token cookie `HttpOnly` and `Secure`; the API now rotates it server-side and no longer relies on JavaScript to persist refresh tokens.
- Keep the bundled Web container on internal HTTP only.
- Keep `Runtime__Security__EnableHsts=false` and `Runtime__Security__EnableHttpsRedirection=false` when the API is only reachable through the internal Web proxy.
- Re-enable both API settings only if you expose the API itself directly over HTTPS and there is no outer proxy layer already responsible for redirects and HSTS.

Use `Runtime__Security__RefreshTokenCookieSameSite=Strict` for the standard same-site deployment model shown in this repository, including `shop.example.com` and `api.shop.example.com`. Only relax it to `None` if the browser frontend truly lives on a different site and must send the refresh cookie cross-site; if you do that, keep HTTPS and browser credentials enabled end to end.

The provided [BlazorShop.Presentation/BlazorShop.Web/nginx.conf](../BlazorShop.Presentation/BlazorShop.Web/nginx.conf) is intentionally HTTP-only for the internal hop and should not be treated as the public TLS endpoint.

Its shared response security headers live in [nginx-security-headers.conf](../BlazorShop.Presentation/BlazorShop.Web/nginx-security-headers.conf), copied into the image as `/etc/nginx/snippets/blazorshop-security-headers.conf`. nginx stops inheriting server-level `add_header` directives inside any `location` that declares its own `add_header`, so every such location must `include` the snippet again. CI checks the built Web image with `scripts/verify-web-security-headers.sh` (HTML, SPA fallback, CSS/JS and 404 responses). These headers do not replace a production CSP or edge-level TLS/HSTS policy.

The Storefront sends the same four headers from its own pipeline (`StorefrontResponseHeaders.ApplySecurityHeaders`), before static files, so pages, assets, redirects and the 404, 405 and 503 responses carry them. Keep the values equal in both places. `X-Frame-Options: DENY` means that no other site, including your own, can show the shop in a frame. CI checks the built Storefront image, including HSTS, with `scripts/verify-storefront-security-headers.sh`.

## Standard Container Deployment

If you want a conventional deployment path outside Aspire AppHost, use the repository Dockerfiles together with `compose.production.yml`.

Required environment variables before startup:

- `BLAZORSHOP_DB_PASSWORD`
- `BLAZORSHOP_JWT_KEY`
- `BLAZORSHOP_API_BASE_URL`
- `BLAZORSHOP_CLIENT_APP_BASE_URL`
- `BLAZORSHOP_STOREFRONT_BASE_URL`

Card payments are disabled by default, which is appropriate for a demonstration deployment. Set `BLAZORSHOP_STRIPE_ENABLED=true` only when Stripe is intentionally enabled; in that case, `BLAZORSHOP_STRIPE_SECRET_KEY` and `BLAZORSHOP_STRIPE_WEBHOOK_SECRET` must also be populated from Stripe.

`BLAZORSHOP_COMMERCE_CURRENCY` defines the immutable purchase currency copied to new orders and payment transactions. It defaults to `EUR` in the Compose template and startup accepts only the explicitly supported `EUR`, `GBP`, and `USD` codes.

When `BLAZORSHOP_EMAIL_ENABLED=true` (the default), these are also required by application startup validation:

- `BLAZORSHOP_EMAIL_FROM`
- `BLAZORSHOP_EMAIL_SMTP_SERVER`
- `BLAZORSHOP_EMAIL_USERNAME`
- `BLAZORSHOP_EMAIL_PASSWORD`

Optional compose overrides:

- `BLAZORSHOP_EMAIL_ENABLED`
- `BLAZORSHOP_EMAIL_DISPLAY_NAME`
- `BLAZORSHOP_EMAIL_SMTP_PORT`
- `BLAZORSHOP_EMAIL_USE_SSL`
- `BLAZORSHOP_REQUIRE_CONFIRMED_ACCOUNT`
- `BLAZORSHOP_REQUIRE_CONFIRMED_EMAIL`
- `BLAZORSHOP_CART_COOKIE_DOMAIN` (see below)
- `BLAZORSHOP_DB_APP_USER` and `BLAZORSHOP_DB_APP_PASSWORD` (see below)

### Shared cart cookie domain

The storefront and the client app keep the cart in the `my-cart` cookie. When they run on different subdomains, both must write it for the same parent domain; otherwise checkout shows an empty cart.

- Set `BLAZORSHOP_CART_COOKIE_DOMAIN` to the closest parent domain that contains both hosts, for example `.shop.example.com` for `shop.example.com` and `account.shop.example.com`. Compose passes it to the storefront (`CartCookie__Domain`) and to the Web container, which serves it as `/js/cartCookieConfig.js`. A static client deployment without that container must edit `wwwroot/js/cartCookieConfig.js` instead.
- The Compose default is `.unrealbg.com`, like the demo session cookie. Unlike `BLAZORSHOP_DEMO_COOKIE_DOMAIN` (`:-`), this variable intentionally uses `-`: omitting it gives `.unrealbg.com`, while setting it explicitly empty (`BLAZORSHOP_CART_COOKIE_DOMAIN=`) disables sharing and keeps host-only cookies. A host outside the configured domain ignores the value and keeps a host-only cookie, so localhost and single-host deployments need no change. Never use a public suffix such as `.com` or `.co.uk`: browsers reject such cookies.
- The cookie is sent to every host under that domain and any of them can change it. It holds only product IDs, quantities and display prices; the API still validates prices and stock at checkout.
- On the first page load after the upgrade, an existing host-only cart becomes the shared cart. If a shared cart already exists, it wins and the host-only copy is deleted.
- After a rollback to a release without this setting, or after clearing the value, a browser that already has the shared cookie can keep showing that old cart until the cookie expires (30 days) or the visitor deletes it.

### Least-privilege database role

In the official PostgreSQL image `POSTGRES_USER` is a superuser. Without further settings the API connects as that role (`blazorshop`), so a flaw in the API could reach server files, run programs in the database container and change every database and role. `scripts/provision-app-db-role.sh` prepares the role `blazorshop_app` for the API instead:

- it is not a superuser, cannot create databases or roles, and cannot bypass row security;
- it owns the tables in schema `public` and may create objects there, because the API applies migrations at startup. It does not own the schema or the database;
- it may create temporary tables, which demo workspaces need.

The role can still change or drop the shop's own tables, so backups stay as important as before.

| Variable | Value |
|---|---|
| `BLAZORSHOP_DB_APP_USER` | `blazorshop_app` |
| `BLAZORSHOP_DB_APP_PASSWORD` | a new secret of 32 to 128 letters and digits, for example from `openssl rand -hex 32`; not the bootstrap password |

Set both or neither. Without them the API connects as `blazorshop`, as before. `BLAZORSHOP_DB_PASSWORD` and the `postgres` service do not change, and backups keep using `blazorshop`.

To switch, take a backup, add both variables to `.env`, and run on the Docker host:

```bash
sed -n 's/^BLAZORSHOP_DB_APP_PASSWORD=//p' .env | bash scripts/provision-app-db-role.sh <postgres-container> &&
docker compose -f compose.production.yml up -d --no-build --no-deps api &&
docker compose -f compose.production.yml up -d --no-build --no-deps --force-recreate web
```

Pass the same Compose project name and override files that the deployment uses. The script needs `provision-app-db-role.sql` next to it. It works in one transaction with a 5-second lock timeout, and prints no password. It can run while the API is up, but requests can stall for a few seconds, so choose a quiet moment. Continue only after its `OK role=...` line; run it again if it reports a lock timeout or a deadlock. Always recreate `web` after `api`: nginx resolves the API address only when it starts.

**After every database restore, run the script again before starting the API.** A backup taken before the switch gives the tables back to `blazorshop`, and `pg_restore` applies database-level grants only with `--create`. The API then stops at startup with `permission denied`; running the script and starting the API again fixes it.

**On a new PostgreSQL cluster, create the role before `pg_restore`.** Roles are not part of a `pg_dump` archive, so `pg_restore --exit-on-error` stops at the first object that belongs to a missing role. Run the script on the empty database, restore, then run it once more.

To roll back, remove both variables from `.env`, then recreate `api` and after it `web`. The bootstrap role can use tables that `blazorshop_app` owns, so the database needs no change. Before switching forward again, run the script once more: migrations applied during the rollback created tables that belong to `blazorshop`. Do not roll back this way if the API may have been compromised: an attacker could have left triggers in the application tables, and those would then run as a superuser. The same holds for restoring, as `blazorshop`, a backup taken after the compromise.

## Initial Administrator Bootstrap

Public registration always assigns the `User` role. Create the first administrator as an explicit deployment action before opening a fresh deployment to public traffic. Supply these values from the deployment secret store only for the bootstrap process:

- `AdminBootstrap__Email`
- `AdminBootstrap__Password`
- `AdminBootstrap__FullName`

Run the API with `--bootstrap-admin`. The command applies pending migrations, creates an email-confirmed administrator, and exits before the HTTP server starts. It fails closed if an administrator already exists or if the configured email belongs to any existing account; there is no override/reset mode.

For a direct deployment:

```powershell
dotnet BlazorShop.API.dll --bootstrap-admin
```

For Docker Compose, set the three `AdminBootstrap__*` variables in the current shell from your secret store and forward only their names to the one-off container:

```powershell
docker compose -f compose.production.yml run --rm --build `
  -e AdminBootstrap__Email `
  -e AdminBootstrap__Password `
  -e AdminBootstrap__FullName `
  api --bootstrap-admin
```

Remove the bootstrap variables or secret references after success. Do not place bootstrap credentials in source-controlled appsettings files, Compose files, container images, or command arguments.

Start the full stack after bootstrap completes:

```powershell
docker compose -f compose.production.yml up -d --build
```

To load the bundled sample catalog once after PostgreSQL and the API are healthy, run:

```powershell
docker compose -f compose.production.yml run --rm api --seed-sample-catalog
```

The command applies pending EF Core migrations, upserts the sample categories and products, and exits without starting the HTTP server. It is safe to rerun, but it intentionally restores the bundled sample values for matching sample records.

The API validates SMTP sender settings on startup when email delivery is enabled, so an incomplete mail configuration fails closed.

Notes:

- The compose stack now runs three public-facing services: `storefront` on host port `8080`, `web` on host port `8081`, and `api` only on the private Docker network.
- The `storefront` container is the public SSR shopping surface. Its `PublicUrl:BaseUrl` must match the real public storefront origin and its `ClientApp:BaseUrl` must match the authenticated client origin.
- The Web container fronts the API under its own origin and proxies `/api` and `/uploads` to the API container.
- `compose.production.yml` mounts a named volume at `/app/uploads`, so uploaded files survive API container replacement.
- ASP.NET Core data-protection keys are stored in the `blazorshop-data-protection-keys` volume so protected cookies and tokens survive API container replacement.
- The API resolves uploads under `<content-root>/uploads`; in the production API image the content root is `/app`, so the runtime upload path is exactly `/app/uploads`.
- The bundled Web container is intentionally HTTP-only inside the private Docker network; put TLS termination, HSTS, and port 80 to 443 redirects on the public edge in front of it.
- The compose example fixes the trusted proxy to the Web container IP `172.30.0.10`.
- `Runtime__ForwardedHeaders__KnownProxies__0` and the Web service `ipv4_address` must stay aligned. If you change one, change the other in the same deployment change.
- The compose example also sets `Runtime__ForwardedHeaders__ForwardLimit=1`; keep that value unless you intentionally add another trusted proxy hop directly in front of the API.
- Server-rendered storefront pages read the API over the private network, so the API limits those reads per visitor (`Runtime:RateLimiting:Storefront`, 300 per minute) (per /64 network for IPv6) instead of per storefront container. The storefront names the visitor in `X-BlazorShop-Storefront-Visitor`. The API accepts that header only on a `GET` or `HEAD` whose TCP peer is an address of `Runtime:RateLimiting:Storefront:HostName` and is neither loopback nor a configured forwarded-headers proxy; from anyone else it is removed and ignored. Authentication limits never use it. If the name cannot be resolved, or the storefront reaches the API through a proxy, storefront traffic falls back to the ordinary 60 requests per minute of its address.
- The storefront takes the visitor address from `X-Forwarded-For` and the public scheme from `X-Forwarded-Proto` only when the peer is loopback or listed in `ForwardedHeaders:KnownProxies`. The image defaults to `172.30.0.1`, the gateway of the Compose network, which is where a TLS proxy on the host connects from; set `ForwardedHeaders__KnownProxies__0` if the network changes. Bind the storefront port to loopback, as `compose.vps.yml` does. With the port open to the network, Docker can relay an outside connection from that same gateway address, and such a caller could name any visitor and so avoid the per-visitor limit of the storefront pages; the 60 and 5 per minute limits of direct API calls are not affected.
- The compose example disables API-level HSTS and HTTPS redirection because the API sits behind the Web proxy. If you expose the API directly over HTTPS instead, re-enable both.
- PayPal is not supported: the payment-method list hides the seeded PayPal row, and the former anonymous `GET /api/payment/paypal/capture` stub was removed. Adding PayPal needs a real provider integration and capture flow.

## Logging and Failure Visibility

- API startup/runtime logs go to console and to `BlazorShop.Presentation/BlazorShop.API/log/log*.txt` by default.
- Storefront runtime signals for discovery, redirect, and public catalog failures are emitted as structured log event names such as `public.discovery.sitemap_failure`, `public.redirect.invalid_target_blocked`, and `public.product.service_unavailable`.
- Abandoned card checkouts are reconciled by the API's Stripe checkout sweeper (`StripeCheckoutSweeper:*`, active only when `Stripe:Enabled=true`). Every `PollSeconds` one API instance (a PostgreSQL advisory lock elects it) asks Stripe for the state of up to `BatchSize` pending card checkouts whose session expired more than `GraceMinutes` ago: a paid session completes the order, a session that expired unpaid cancels it and returns the reserved stock, and anything else leaves the stock reserved and is retried later. A pending card checkout without a recorded Stripe session id is never released automatically: the sweeper logs `Stripe checkout sweeper: {Count} pending card checkouts have no Stripe session id` and those orders need manual review.
- Review registration confirmation outbox age, retries, and dead letters alongside SMTP diagnostics. Review the delivery state before retrying a message.
- If storefront handoff routes start returning `503`, check `ClientApp:BaseUrl` on the storefront host first. That is the explicit failure mode when neither standalone config nor service discovery can resolve the authenticated client origin.

## Deployment Smoke Checks

Use these as a minimum post-deploy checklist in addition to the test suites:

1. Fetch the storefront home page and confirm `200` from the public storefront origin.
2. Fetch `/robots.txt` and `/sitemap.xml` from the storefront origin and confirm `200` plus the expected public URLs.
3. Fetch the authenticated client login page from the client-app origin and confirm `200`.
4. Request storefront `/checkout` without auth and confirm it redirects to the configured client-app login handoff.
5. If the API is exposed directly, fetch the readiness path and confirm `200`.

PowerShell examples:

```powershell
Invoke-WebRequest -Uri https://shop.example.com/ | Select-Object StatusCode, StatusDescription
Invoke-WebRequest -Uri https://shop.example.com/robots.txt | Select-Object StatusCode, StatusDescription
Invoke-WebRequest -Uri https://shop.example.com/sitemap.xml | Select-Object StatusCode, StatusDescription
Invoke-WebRequest -Uri https://account.shop.example.com/authentication/login/account | Select-Object StatusCode, StatusDescription
Invoke-WebRequest -Uri https://shop.example.com/checkout -MaximumRedirection 0 -SkipHttpErrorCheck | Select-Object StatusCode, Headers
```

## Image Update Cadence

The production Dockerfiles and compose file pin exact image tags so base-image updates stay explicit and reviewable.

- Review the pinned .NET, nginx, and PostgreSQL tags at least monthly.
- Review them immediately after vendor security advisories or when CI/container scanning flags a base-image issue.
- Review the pins in `compose.production.yml` and the API, Storefront, and Web Dockerfiles when changing a base image.
- Re-run the full release verification after every image bump, even when the application code is unchanged.
- Record the application image digests and their source commit, verify the packaged runtime versions, and scan the exact images that will be deployed. A dependency audit covers a different scope from the container scan.

Current pinned images in this repository:

- PostgreSQL: `postgres:16.13-alpine3.23`
- API, Storefront, and Web build image: `mcr.microsoft.com/dotnet/sdk:10.0.405-noble`
- API and Storefront runtime image: `mcr.microsoft.com/dotnet/aspnet:10.0.16-noble`
- Web runtime image: `nginx:1.30.9-alpine`

The .NET Dockerfile defaults also pin the Microsoft image index digests. The API and Storefront require a patched runtime for [CVE-2026-88092](https://github.com/dotnet/aspnetcore/security/advisories/GHSA-rv87-ccxw-8ggf). CI reads the installed frameworks inside both final images. The [hosted rehearsal](staging-upgrade-restore-rehearsal.md) records the exact OCI digests and scan results separately from production sign-off.

The pinned Noble runtime base already includes the APT security update for [CVE-2026-109518](https://ubuntu.com/security/CVE-2026-109518). The API and Storefront Dockerfiles keep the targeted package upgrade as a safeguard. Review it when changing the base digest.

The pinned nginx base still ships vulnerable BusyBox and zlib packages. The Web Dockerfile upgrades only those packages with `apk`. Review that list when changing the nginx digest, and drop it once the base includes the fixes.

## Storefront SEO Runtime Signals

The SSR storefront now emits structured SEO runtime events for high-signal public-route outcomes only. Watch the event name field in application logs for these values:

- `public.product.resolved`
- `public.product.not_found`
- `public.product.service_unavailable`
- `public.category.resolved`
- `public.category.not_found`
- `public.category.service_unavailable`
- `public.redirect.resolved`
- `public.redirect.loop_blocked`
- `public.redirect.chain_blocked`
- `public.redirect.invalid_target_blocked`
- `public.discovery.sitemap_failure`
- `public.discovery.robots_failure`

Treat these as likely SEO regression signals:

- repeated `public.product.service_unavailable` or `public.category.service_unavailable`: published catalog routes are unstable or the API is degraded
- spikes in `public.product.not_found` or `public.category.not_found`: broken internal links, bad redirects, missing published content, or stale indexed URLs
- any `public.redirect.loop_blocked`, `public.redirect.chain_blocked`, or `public.redirect.invalid_target_blocked`: redirect data needs immediate review before crawlers get trapped or lose canonical consolidation
- any `public.discovery.sitemap_failure` or `public.discovery.robots_failure`: discovery documents are unhealthy and crawl/indexation can regress quickly

First inspection steps:

1. Check whether the failures cluster on one slug, one category, or all published routes.
2. Check the API and storefront deployment health at the same timestamp.
3. For redirect anomalies, inspect the active redirect records for the logged source and target paths.
4. For discovery failures, fetch `/sitemap.xml` and `/robots.txt` directly from the public origin and confirm the current response status, cache headers, and body.

## Storefront SEO Smoke Checks

The test project now includes a live-storefront SEO smoke suite tagged with `Category=SeoSmoke`. It is designed for fast post-deploy or pre-release verification against a running SSR storefront without browser automation.

Run it with:

```powershell
dotnet test BlazorShop.Tests/BlazorShop.Tests.csproj -c Release --filter "Category=SeoSmoke"
```

Required environment variable:

- `BLAZORSHOP_SEO_SMOKE_BASE_URL`: absolute storefront base URL to test, for example `https://shop.example.com/` or `https://localhost:18597/`

Optional environment variables:

- `BLAZORSHOP_SEO_SMOKE_ALLOW_INVALID_CERTIFICATE=true`: only for local/dev HTTPS when the certificate is not trusted
- `BLAZORSHOP_SEO_SMOKE_REQUIRE_CONFIGURATION=true`: useful in CI or release automation; fails the smoke suite if `BLAZORSHOP_SEO_SMOKE_BASE_URL` was not provided
- `BLAZORSHOP_SEO_SMOKE_STATIC_PATH`: defaults to `/about-us`
- `BLAZORSHOP_SEO_SMOKE_CATEGORY_PATH`: defaults to `/category/sneakers`
- `BLAZORSHOP_SEO_SMOKE_PRODUCT_PATH`: defaults to `/product/metro-runner`
- `BLAZORSHOP_SEO_SMOKE_MISSING_PATH`: defaults to `/product/missing-product`
- `BLAZORSHOP_SEO_SMOKE_REDIRECT_SOURCE_PATH`: defaults to `/product/legacy-runner`; set both redirect variables blank to disable the redirect-specific smoke check
- `BLAZORSHOP_SEO_SMOKE_REDIRECT_TARGET_PATH`: defaults to `/product/metro-runner`
- `BLAZORSHOP_SEO_SMOKE_REDIRECT_STATUS_CODE`: defaults to `301`

The default category/product/redirect routes assume the local demo/seeded storefront data already used by the SEO QA layer. For deployed environments that do not carry those demo slugs, set the route variables explicitly to stable published URLs that should always exist.

If `BLAZORSHOP_SEO_SMOKE_BASE_URL` is not set, the smoke tests are skipped by default so the normal full test pass stays green without a live storefront target. For release automation, set both `BLAZORSHOP_SEO_SMOKE_BASE_URL` and `BLAZORSHOP_SEO_SMOKE_REQUIRE_CONFIGURATION=true` so a missing target configuration fails the smoke stage instead of being skipped.

Local example:

```powershell
$env:BLAZORSHOP_SEO_SMOKE_BASE_URL = "https://localhost:18597/"
$env:BLAZORSHOP_SEO_SMOKE_ALLOW_INVALID_CERTIFICATE = "true"
dotnet test BlazorShop.Tests/BlazorShop.Tests.csproj -c Release --filter "Category=SeoSmoke"
```

Deployed-environment example:

```powershell
$env:BLAZORSHOP_SEO_SMOKE_BASE_URL = "https://shop.example.com/"
$env:BLAZORSHOP_SEO_SMOKE_STATIC_PATH = "/about-us"
$env:BLAZORSHOP_SEO_SMOKE_CATEGORY_PATH = "/category/sneakers"
$env:BLAZORSHOP_SEO_SMOKE_PRODUCT_PATH = "/product/metro-runner"
$env:BLAZORSHOP_SEO_SMOKE_MISSING_PATH = "/product/missing-product"
$env:BLAZORSHOP_SEO_SMOKE_REDIRECT_SOURCE_PATH = "/product/legacy-runner"
$env:BLAZORSHOP_SEO_SMOKE_REDIRECT_TARGET_PATH = "/product/metro-runner"
dotnet test BlazorShop.Tests/BlazorShop.Tests.csproj -c Release --filter "Category=SeoSmoke"
```

Smoke checks currently verify:

- home, one static page, one category page, and one product page return `200`, expose a single expected canonical, stay indexable, emit expected JSON-LD types, and avoid obvious broken asset references
- one missing product/category route returns `404` without canonical or structured data and keeps `noindex, nofollow` protection on the response
- `/sitemap.xml` returns XML and includes the critical smoke URLs
- `/robots.txt` returns plain text and references the sitemap URL
- one deterministic old-slug redirect returns the expected redirect status and target when configured

Release-blocker guidance:

- Treat any failing smoke assertion as a release blocker for the checked environment.
- If the redirect smoke check is intentionally disabled because no deterministic old slug exists in that environment, that skip is acceptable, but the other smoke checks should still pass before traffic is opened.

## Development Auth Smoke Checks

The test project also includes a live auth smoke suite tagged with `Category=AuthSmoke`. It is intended for local Development or other disposable environments where open registration is allowed and Identity confirmation is disabled for smoke users.

Run it with:

```powershell
dotnet test BlazorShop.Tests/BlazorShop.Tests.csproj -c Release --filter "Category=AuthSmoke"
```

Required environment variables:

- `BLAZORSHOP_AUTH_SMOKE_API_BASE_URL`: absolute API base URL or authentication base URL, for example `https://localhost:7094/` or `https://localhost:7094/api/authentication/`
- `BLAZORSHOP_AUTH_SMOKE_STOREFRONT_BASE_URL`: absolute storefront base URL, for example `https://localhost:18597/`
- `BLAZORSHOP_AUTH_SMOKE_CLIENT_APP_BASE_URL`: absolute authenticated client base URL, for example `https://localhost:7258/`

Optional environment variables:

- `BLAZORSHOP_AUTH_SMOKE_ALLOW_INVALID_CERTIFICATE=true`: only for local/dev HTTPS when the certificate is not trusted
- `BLAZORSHOP_AUTH_SMOKE_REQUIRE_CONFIGURATION=true`: useful in CI or scripted smoke stages; fails the suite if the required auth smoke URLs were not provided
- `BLAZORSHOP_AUTH_SMOKE_REFRESH_COOKIE_NAME`: override only if `Runtime:Security:RefreshTokenCookieName` is intentionally changed from the default `__Host-blazorshop-refresh`

Local example:

```powershell
$env:BLAZORSHOP_AUTH_SMOKE_API_BASE_URL = "https://localhost:7094/"
$env:BLAZORSHOP_AUTH_SMOKE_STOREFRONT_BASE_URL = "https://localhost:18597/"
$env:BLAZORSHOP_AUTH_SMOKE_CLIENT_APP_BASE_URL = "https://localhost:7258/"
$env:BLAZORSHOP_AUTH_SMOKE_ALLOW_INVALID_CERTIFICATE = "true"
dotnet test BlazorShop.Tests/BlazorShop.Tests.csproj -c Release --filter "Category=AuthSmoke"
```

Auth smoke checks currently verify:

- a unique disposable user can register successfully through `api/authentication/create`
- login issues a refresh-token cookie, `refresh-token` succeeds, and `logout` clears the browser session cookie
- storefront `/checkout` redirects anonymous users to the client-app login handoff, authenticated users to the client-app checkout handoff, and reverts to anonymous behavior after logout

Safety note:

- This suite creates real users and assumes Development-style confirmation bypass. Do not run it against a strict Production environment unless that environment is explicitly configured for disposable smoke registrations.

## Pre-release Verification

Run this checklist before promoting a release candidate.

1. Run `dotnet test BlazorShop.sln -c Release`.
2. Verify the focused archive suite passes on the Compose PostgreSQL 16 image and the full regression suite passes on PostgreSQL 17; retain the image digest output from CI.
3. Run `npm ci --include=dev`, the full-tree high/critical npm audit gate, and the separate runtime-only audit described in `docs/dependency-security.md`.
4. Run `dotnet test BlazorShop.Tests/BlazorShop.Tests.csproj -c Release --filter "Category=SeoSmoke"` against the actual running storefront environment with `BLAZORSHOP_SEO_SMOKE_BASE_URL` and any required route overrides set.
5. Run `docker compose -f compose.production.yml config` with the production-required environment variables available.
6. Run `docker compose -f compose.production.yml build api storefront web` in an isolated build environment. Record the verified image digests before promotion.
7. Rehearse the migration and restore with isolated staging data. The API applies migrations on startup by default. Verify the full migration history before opening traffic.
8. Smoke test login, refresh, logout, and upload persistence against the deployed environment.

Suggested smoke-test focus:

- Sign in with a normal user and verify the authenticated UI state updates.
- Let the access token expire or simulate a stale token and confirm the refresh-cookie flow still restores the session.
- Log out and confirm the browser session becomes anonymous again.
- Upload a test image, restart or replace the API container, and confirm the file still exists under the mounted uploads volume.

The GitHub Actions workflow `ci` runs the full PostgreSQL 17 regression suite, npm audit gates, Release build, production Compose rendering, and API/Storefront/Web image builds. Its focused `postgres16-archive` job runs the archive safety suite on the production Compose database version. The checklist above intentionally retains backup rehearsal and post-deploy smoke-test steps that CI cannot prove on its own.

## Deployment Checklist

For an upgrade that changes the schema, keep the edge in maintenance from the writer drain through backup, migration, and private smoke. Drain all application and background writers and verify a consistent database, uploads, and Data Protection checkpoint before the first target API startup. Keep a protected off-host copy. Test recovery with the exact rollback images in an isolated environment before the maintenance window.

1. Put all secrets in the platform secret store or injected environment variables.
2. Apply `docs/production.appsettings.example.json` as a deployment-only override file or convert it to environment variables.
3. Remove any extra `AllowedOrigins` entries you do not actually serve in production.
4. Leave forwarded headers disabled unless a reverse proxy or ingress is really in front of the API.
5. If forwarded headers are enabled, trust only the exact proxy IPs or CIDR blocks that should be allowed to set `X-Forwarded-*` headers.
6. Start the target API with the edge in maintenance. Verify the exact expected migration history, database readiness, allowed origins, and forwarded-header mode. If startup fails, stop target writers and establish the last committed migration before retrying or restoring.
7. Confirm the production email sender settings are populated with real values and that startup did not fail email-options validation.
8. If production health endpoints are enabled, verify them through a private probe. `/health` includes database connectivity and `/alive` checks liveness. Verify the migration history separately.
9. Verify that a browser preflight request from the public web origin succeeds against a public API endpoint.
10. Verify that public traffic is throttled as expected while authenticated flows still work.
11. Upload a test image and confirm it still exists after an API container restart.
12. If Stripe is enabled, register `https://<api-host>/api/stripe/webhook` for `checkout.session.completed`, `checkout.session.async_payment_succeeded`, `checkout.session.async_payment_failed`, and `checkout.session.expired`; store its signing secret in `BLAZORSHOP_STRIPE_WEBHOOK_SECRET`.
13. If Stripe is enabled, rehearse checkout and webhook delivery against the Stripe sandbox on an isolated, representative topology. Verify that a pending order becomes `Paid` after a valid signed webhook. Review retry behavior during maintenance and document how to reconcile external effects after the checkpoint.
14. For the #95 checkout-history cleanup, follow the non-rolling [legacy archive cutover and rollback procedure](legacy-checkout-archive.md). For an upgrade that spans multiple migrations, use the verified recovery checkpoint and reconcile writes and provider effects that occurred after it.

## GitHub Branch Protection

These settings cannot be enforced from source files alone, so apply them in the GitHub repository settings.

1. Protect the default branch you actually merge into, usually `main`.
2. Require pull requests before merging.
3. Require at least one approval.
4. Dismiss stale approvals when new commits are pushed.
5. Require conversation resolution before merge.
6. Require the CI job from `.github/workflows/ci.yml`; in GitHub this is typically shown as `build-test` under the `ci` workflow, often rendered as `ci / build-test`.
7. Block force pushes and branch deletion.

## Smoke Tests

Run these commands after deployment and replace the host names with the real production hosts.

```powershell
Invoke-WebRequest https://api.shop.example.com/health -UseBasicParsing
Invoke-WebRequest https://api.shop.example.com/alive -UseBasicParsing

$headers = @{
  Origin = "https://shop.example.com"
  "Access-Control-Request-Method" = "GET"
}

Invoke-WebRequest -Method Options "https://api.shop.example.com/api/product/all" -Headers $headers -UseBasicParsing
```

Expected results:

- `/health`: `200` with `{"status":"Healthy"}` when production health exposure is enabled.
- `/alive`: `200` with `{"status":"Healthy"}` when production health exposure is enabled.
- CORS preflight: `200` or `204` with `Access-Control-Allow-Origin: https://shop.example.com`.
