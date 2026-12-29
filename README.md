# BlazorShop

[![CI](https://github.com/unrealbg/BlazorShop/actions/workflows/ci.yml/badge.svg)](https://github.com/unrealbg/BlazorShop/actions/workflows/ci.yml)

BlazorShop is an open-source, opinionated .NET 10 e-commerce starter and reference application built with ASP.NET Core, Blazor, PostgreSQL and .NET Aspire. It combines a server-rendered public storefront, a Blazor WebAssembly customer and admin workspace, an ASP.NET Core Web API, a Docker deployment and an isolated live demo.

<table>
  <tr>
    <td width="50%" align="center">
      <a href="docs/screenshots/storefront-home.webp"><img src="docs/screenshots/storefront-home.webp" alt="Storefront home page with navigation, search and a featured product"></a><br>
      <sub>Storefront home</sub>
    </td>
    <td width="50%" align="center">
      <a href="docs/screenshots/storefront-product.webp"><img src="docs/screenshots/storefront-product.webp" alt="Product page with image, price, size selector and available variants"></a><br>
      <sub>Product page with price and variants</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center">
      <a href="docs/screenshots/checkout-shipping.webp"><img src="docs/screenshots/checkout-shipping.webp" alt="Checkout with cart, shipping address and an order summary that shows the shipping fee and the amount left for free shipping"></a><br>
      <sub>Checkout with address, shipping fee and free-shipping hint</sub>
    </td>
    <td width="50%" align="center">
      <a href="docs/screenshots/admin-dashboard.webp"><img src="docs/screenshots/admin-dashboard.webp" alt="Admin dashboard with revenue, order counts and sales charts"></a><br>
      <sub>Admin dashboard</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center">
      <a href="docs/screenshots/admin-products.webp"><img src="docs/screenshots/admin-products.webp" alt="Admin product list with thumbnails, prices and stock"></a><br>
      <sub>Admin products by category</sub>
    </td>
    <td width="50%" align="center">
      <a href="docs/screenshots/admin-orders.webp"><img src="docs/screenshots/admin-orders.webp" alt="Admin orders with a dialog for carrier, tracking number, fulfillment status and admin note"></a><br>
      <sub>Admin orders: tracking, status and admin note</sub>
    </td>
  </tr>
</table>

More screens are in [Screenshots](#screenshots).

## Table of Contents
- [Who Is It For?](#who-is-it-for)
- [Architecture](#architecture)
- [Features](#features)
- [Screenshots](#screenshots)
- [Live Demo](#live-demo)
- [Requirements](#requirements)
- [Getting Started](#getting-started)
- [Tests](#tests)
- [Production Deployment](#production-deployment)
- [Project Status and Limitations](#project-status-and-limitations)
- [Documentation](#documentation)
- [Contributing](#contributing)
- [License](#license)

## Who Is It For?
- Developers looking for a practical .NET 10 / Blazor e-commerce starter or reference architecture.
- Small and medium businesses that want to bootstrap a .NET-based online shop and adapt it to their own requirements.
- Developers exploring ASP.NET Core, Blazor, EF Core, PostgreSQL, Aspire and layered architecture in a non-trivial project.

## Architecture

```mermaid
flowchart LR
    Visitor([Visitor]) --> Storefront["BlazorShop.Storefront<br/>Blazor SSR"]
    User([Customer / Admin]) --> Web["BlazorShop.Web<br/>Blazor WebAssembly + Nginx"]
    Storefront --> API["BlazorShop.API<br/>ASP.NET Core 10"]
    Web --> API
    API --> DB[("PostgreSQL 16")]
    API -.-> Stripe([Stripe])
    API -.-> SMTP([SMTP])
```

The API follows Clean Architecture: the domain has no infrastructure dependencies, application services own the use cases, and entity/DTO mapping is explicit C# code with no mapping library.

| Project | Responsibility |
|---|---|
| `BlazorShop.Domain` | Entities, contracts and order lifecycle rules |
| `BlazorShop.Application` | DTOs, use cases, validation and explicit mappers |
| `BlazorShop.Infrastructure` | EF Core, repositories, Identity, email, payments and demo workspaces |
| `BlazorShop.Presentation/BlazorShop.API` | Web API, authentication, rate limiting and runtime configuration |
| `BlazorShop.Presentation/BlazorShop.Storefront` | Server-rendered public shop, SEO metadata and cart |
| `BlazorShop.Presentation/BlazorShop.Web` | WebAssembly workspace for accounts, checkout and administration |
| `BlazorShop.Presentation/BlazorShop.Web.Shared` | Client models and services shared by the workspace |
| `BlazorShop.AppHost`, `BlazorShop.ServiceDefaults` | .NET Aspire orchestration, telemetry, health checks and HTTP resilience |
| `BlazorShop.Tests`, `BlazorShop.E2E`, `BlazorShop.StagingRehearsal` | Unit and integration, browser, and upgrade/restore tests |

**Main technologies:** .NET 10, ASP.NET Core Identity, EF Core 10 with Npgsql, FluentValidation, Stripe, Serilog, OpenTelemetry, Swagger/OpenAPI, Tailwind CSS, xUnit, Playwright, Docker and Nginx.

## Features

**Storefront and SEO**
- Server-rendered home, catalog, category and product pages with clean slugs (`/category/{slug}`, `/product/{slug}`)
- Search, sorting, category filtering and pagination that work without JavaScript
- Per-page metadata, structured data, managed redirects, `/sitemap.xml` and `/robots.txt`

**Checkout, shipping and payments**
- Persistent cart with product variants, and server-side price and stock checks at checkout
- Shipping address per order, prefilled from the customer profile
- Configurable shipping fee with an optional free-shipping threshold
- Stripe card payments, cash on delivery and bank transfer; each method appears only when it is configured
- Idempotent checkout, stock reservations and immutable order snapshots
- Background reconciliation of abandoned Stripe checkouts, and a **Payment Events** queue for payments that need an operator

**Customer account**
- Registration with email confirmation, profile and default shipping address
- Order history with status, totals, address and tracking
- Password change, and email change that takes effect only after the new address is confirmed

**Admin back office**
- Dashboard, products, variants, categories, inventory, users, SEO, redirects and settings
- Orders with a separate order, payment and fulfillment status, tracking details, internal notes and cancellation of unpaid card and bank-transfer orders
- Audit log for sensitive changes, and protection against removing the last administrator

**Isolated demo workspace**
- One-click customer and administrator sessions, each with a private temporary copy of the shop
- Demo sessions never reach Stripe, SMTP or the shared shop data

**Security hardening**
- Short-lived access tokens bound to the account security stamp, so a lock or role change invalidates them
- Atomic refresh-token rotation with replay detection and an absolute session lifetime
- Content Security Policy and security headers on the workspace
- Rate limits per client, per user and per storefront visitor, so one visitor cannot use up the limit of others
- Optional least-privilege PostgreSQL role (`blazorshop_app`) for the API instead of the database superuser

## Screenshots
The main screens are at the top of this page. Open a group below for the rest. All of them come from a local stack with the bundled sample catalog and synthetic customers, orders and payment events.

<details>
<summary><strong>Storefront &amp; Checkout</strong> (2 screenshots)</summary>

<table>
  <tr>
    <td width="50%" align="center">
      <a href="docs/screenshots/storefront-catalog.webp"><img src="docs/screenshots/storefront-catalog.webp" alt="Catalog page with a filter panel and product cards"></a><br>
      <sub>Catalog with search, category filter and sorting</sub>
    </td>
    <td width="50%" align="center">
      <a href="docs/screenshots/checkout-payment.webp"><img src="docs/screenshots/checkout-payment.webp" alt="Dialog with credit card, cash on delivery and bank transfer payment methods"></a><br>
      <sub>Payment choice: card (Stripe), cash on delivery or bank transfer</sub>
    </td>
  </tr>
</table>

</details>

<details>
<summary><strong>Customer Account &amp; Demo</strong> (4 screenshots)</summary>

<table>
  <tr>
    <td width="50%" align="center">
      <a href="docs/screenshots/auth-login-demo.webp"><img src="docs/screenshots/auth-login-demo.webp" alt="Sign-in form with customer demo and administrator demo buttons"></a><br>
      <sub>Sign-in page with the demo workspace buttons</sub>
    </td>
    <td width="50%" align="center">
      <a href="docs/screenshots/account-orders.webp"><img src="docs/screenshots/account-orders.webp" alt="Customer order history with order, payment and fulfillment status"></a><br>
      <sub>Order history with status and tracking</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center">
      <a href="docs/screenshots/account-profile-address.webp"><img src="docs/screenshots/account-profile-address.webp" alt="Profile form with contact details and a default shipping address"></a><br>
      <sub>Profile and default shipping address</sub>
    </td>
    <td width="50%" align="center">
      <a href="docs/screenshots/account-security.webp"><img src="docs/screenshots/account-security.webp" alt="Account settings with password change and email change forms"></a><br>
      <sub>Password and email change</sub>
    </td>
  </tr>
</table>

</details>

<details>
<summary><strong>Admin Back Office</strong> (4 screenshots)</summary>

<table>
  <tr>
    <td width="50%" align="center">
      <a href="docs/screenshots/admin-categories.webp"><img src="docs/screenshots/admin-categories.webp" alt="Admin category list with edit and delete actions"></a><br>
      <sub>Categories</sub>
    </td>
    <td width="50%" align="center">
      <a href="docs/screenshots/admin-inventory.webp"><img src="docs/screenshots/admin-inventory.webp" alt="Admin inventory with stock levels for products and variants"></a><br>
      <sub>Inventory for products and variants</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center">
      <a href="docs/screenshots/admin-payment-events.webp"><img src="docs/screenshots/admin-payment-events.webp" alt="Payment events list with unresolved and resolved Stripe events"></a><br>
      <sub>Stripe payment events that need attention</sub>
    </td>
    <td width="50%" align="center">
      <a href="docs/screenshots/admin-settings.webp"><img src="docs/screenshots/admin-settings.webp" alt="Admin shipping settings with a standard fee and a free-shipping threshold"></a><br>
      <sub>Shipping fee and free-shipping threshold</sub>
    </td>
  </tr>
</table>

</details>

<details>
<summary><strong>Mobile</strong> (4 screenshots)</summary>

<table>
  <tr>
    <td width="50%" align="center">
      <a href="docs/screenshots/mobile-storefront-home.webp"><img src="docs/screenshots/mobile-storefront-home.webp" width="240" alt="Storefront home page on a phone"></a><br>
      <sub>Storefront home</sub>
    </td>
    <td width="50%" align="center">
      <a href="docs/screenshots/mobile-storefront-product.webp"><img src="docs/screenshots/mobile-storefront-product.webp" width="240" alt="Product page on a phone"></a><br>
      <sub>Product page</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center">
      <a href="docs/screenshots/mobile-account-orders.webp"><img src="docs/screenshots/mobile-account-orders.webp" width="240" alt="Customer order history on a phone"></a><br>
      <sub>Customer orders</sub>
    </td>
    <td width="50%" align="center">
      <a href="docs/screenshots/mobile-admin-orders.webp"><img src="docs/screenshots/mobile-admin-orders.webp" width="240" alt="Admin orders on a phone"></a><br>
      <sub>Admin orders</sub>
    </td>
  </tr>
</table>

</details>

## Live Demo

- Public storefront: https://shop.unrealbg.com
- Customer and admin workspace: https://account.unrealbg.com

Open the demo options on the sign-in page and choose **Customer demo** or **Administrator demo**; no registration is needed. Each session starts with the published catalog and its own users, orders, settings and uploads. Changes are visible in the workspace and the storefront of that session only.

A session expires after 30 minutes of inactivity and is deleted on sign-out. Card payments are disabled in the demo; the other payment methods can be explored safely.

## Requirements
- .NET 10 SDK `10.0.403` or a later `10.0.4xx` patch, as pinned in [`global.json`](global.json)
- Node.js 24 with npm, the version used in CI; building the Web project restores its packages and compiles Tailwind CSS
- Docker Desktop or another compatible container runtime, for Aspire, Docker Compose and the PostgreSQL and browser tests
- Optional: Stripe keys, SMTP credentials and bank account details for the features that use them

## Getting Started

```bash
git clone https://github.com/unrealbg/BlazorShop.git
cd BlazorShop
```

### Option A: .NET Aspire (recommended for development)

Set a signing key once. It stays in user secrets, outside the repository:

```bash
dotnet user-secrets set "Jwt:Key" "<random value, at least 64 characters>" --project BlazorShop.Presentation/BlazorShop.API
dotnet run --project BlazorShop.AppHost
```

The AppHost starts PostgreSQL, the API, the Storefront and the Web workspace, and the console prints the dashboard link. In Development the API applies migrations and loads the sample catalog on startup.

| Service | Default address |
|---|---|
| Storefront | https://localhost:18597 |
| Web workspace | https://localhost:7258 |
| API and Swagger UI | https://localhost:7094/swagger |

### Option B: Docker Compose

Create a `.env` file in the repository root and never commit it. Generate each secret separately, for example with `openssl rand -hex 48`:

```dotenv
BLAZORSHOP_DB_PASSWORD=<random value>
BLAZORSHOP_JWT_KEY=<another random value>
BLAZORSHOP_API_BASE_URL=http://localhost:8081
BLAZORSHOP_CLIENT_APP_BASE_URL=http://localhost:8081
BLAZORSHOP_STOREFRONT_BASE_URL=http://localhost:8080
BLAZORSHOP_CART_COOKIE_DOMAIN=
BLAZORSHOP_DEMO_COOKIE_DOMAIN=localhost
BLAZORSHOP_EMAIL_ENABLED=false
BLAZORSHOP_REQUIRE_CONFIRMED_ACCOUNT=false
BLAZORSHOP_REQUIRE_CONFIRMED_EMAIL=false
```

Load the sample catalog, then start the stack:

```bash
docker compose -f compose.production.yml run --rm --build api --seed-sample-catalog
docker compose -f compose.production.yml up -d --build
```

The storefront runs at http://localhost:8080 and the workspace at http://localhost:8081. These values are for local use only; see [Production Deployment](#production-deployment) for a real host.

### Create the first administrator

Public registration always creates a customer. To try the back office without an account, use the demo buttons on the sign-in page; Compose enables them by default. For a real administrator, provide `AdminBootstrap__Email`, `AdminBootstrap__Password` and `AdminBootstrap__FullName` as environment variables and run the one-time command:

```bash
docker compose -f compose.production.yml run --rm -e AdminBootstrap__Email -e AdminBootstrap__Password -e AdminBootstrap__FullName api --bootstrap-admin
```

It refuses to run when an administrator already exists. The [runbook](docs/production-runbook.md#initial-administrator-bootstrap) also covers running it without Compose.

### Configuration

Keep secrets in user secrets, environment variables or a secret store, never in source control.

| Section | Purpose |
|---|---|
| `ConnectionStrings:DefaultConnection` | PostgreSQL connection; Aspire and Compose set it for you |
| `Jwt` | Signing key, issuer and audience |
| `Commerce:Currency` | Store currency: `EUR`, `GBP` or `USD` |
| `Stripe` | Card payments; disabled by default |
| `BankTransfer` | Bank transfer; offered only when the account details [pass validation](docs/bank-transfer-configuration-guard.md) |
| `EmailSettings` | SMTP delivery, including [registration confirmations](docs/registration-confirmation-outbox.md) |
| `Runtime` | CORS, forwarded headers, HTTPS/HSTS, cookies and rate limits |

The shipping fee and the free-shipping threshold are set in the workspace under **Admin → Settings → Shipping**.

## Tests

```bash
dotnet test BlazorShop.Tests/BlazorShop.Tests.csproj -c Release
```

`BlazorShop.E2E` runs the real API, Storefront and Web projects in a browser through Aspire and a disposable PostgreSQL 16 database. It needs a one-time browser installation; see [Browser end-to-end tests](docs/browser-e2e.md). `BlazorShop.StagingRehearsal` checks upgrades and backup restore; see [the rehearsal guide](docs/staging-upgrade-restore-rehearsal.md).

GitHub Actions runs the unit, PostgreSQL and browser suites on pull requests.

## Production Deployment

[`compose.production.yml`](compose.production.yml) runs the Storefront, Web, API and PostgreSQL as separate containers behind your own TLS proxy. Before going live, read the [production runbook](docs/production-runbook.md), in particular:

- [Environment variables](docs/production-runbook.md#environment-variable-mapping)
- [Shared cart cookie domain](docs/production-runbook.md#shared-cart-cookie-domain) for a storefront and workspace on different subdomains
- [Least-privilege database role](docs/production-runbook.md#least-privilege-database-role)
- [Deployment checklist](docs/production-runbook.md#deployment-checklist)

Set `BLAZORSHOP_DEMO_ENABLED=false` for a real shop; the Compose file enables demo sessions by default.

## Project Status and Limitations

BlazorShop is actively developed, and the public demo runs from this repository. The [issue tracker](https://github.com/unrealbg/BlazorShop/issues) is the backlog; this README describes only what is on `master`. Known limits:

- **Shipping:** one flat fee and one free-shipping threshold for the whole shop. There are no zones, weights or carrier integrations.
- **Currency:** one store currency, and some pages show prices with a fixed `€` sign.
- **Payments:** refunds are made in the Stripe Dashboard. Payment Events records the outcome but does not move money.
- **Email:** registration confirmations use a durable outbox. Broader transactional email is tracked in [#52](https://github.com/unrealbg/BlazorShop/issues/52).
- **CSP:** the workspace still loads two assets from public CDNs ([#26](https://github.com/unrealbg/BlazorShop/issues/26)).
- **Accessibility and performance:** no full certification is claimed ([#31](https://github.com/unrealbg/BlazorShop/issues/31), [#42](https://github.com/unrealbg/BlazorShop/issues/42)).
- **Search indexing:** `/catalog` and search results are `noindex`; product and category pages can be indexed.

Before using it for a real shop, verify your own merchant details, legal texts, payment provider setup and recovery procedure.

## Documentation

| Topic | Documents |
|---|---|
| Operations | [Production runbook](docs/production-runbook.md) · [Staging upgrade and restore rehearsal](docs/staging-upgrade-restore-rehearsal.md) · [Production recovery qualification](docs/r09-production-recovery-qualification.md) |
| Configuration examples | [API](docs/production.appsettings.example.json) · [Storefront](docs/storefront.production.appsettings.example.json) |
| Orders and payments | [Order, payment and fulfillment lifecycle](docs/order-lifecycle.md) · [Bank transfer validation](docs/bank-transfer-configuration-guard.md) · [Legacy checkout archive](docs/legacy-checkout-archive.md) |
| Security | [Security policy](SECURITY.md) · [Atomic refresh rotation](docs/security/atomic-refresh-rotation.md) · [Account lockout and refresh](docs/security/account-lockout-refresh.md) · [Storefront session observation](docs/security/storefront-session-observation.md) · [Demo session isolation](docs/demo-jwt-session-isolation-review.md) · [Dependency security](docs/dependency-security.md) |
| Testing | [Browser end-to-end tests](docs/browser-e2e.md) |

## Contributing

Bug reports and pull requests are welcome. Read [CONTRIBUTING.md](CONTRIBUTING.md) and the [Code of Conduct](CODE_OF_CONDUCT.md) first. For an existing issue, use its acceptance criteria as the scope and keep unrelated refactoring out of the same pull request. Report vulnerabilities privately, as described in [SECURITY.md](SECURITY.md).

## License

Released under the [MIT License](LICENSE.txt). Created and maintained by [unrealbg](https://github.com/unrealbg).
