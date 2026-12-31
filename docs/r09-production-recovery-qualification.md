# R09 production recovery qualification

The R09 production cutover is **COMPLETE**. Production moved from the baseline below to `8253a5ae0e050fe062e58d38ccde4f24c4b1b711` on 2026-12-23: see [Production cutover](#production-cutover-2026-12-23). Later releases have since replaced that version, and the hardening items left open after the cutover are closed: see [Current production state](#current-production-state-2026-12-31). The owner had accepted both gates below as **PASS** before it. Any later deployment, rollback or infrastructure change needs its own owner approval. The hosted rehearsal uses synthetic data, localhost edge traffic and reconstructed baseline images. Gate 2 used a real production backup and the archived production images.

The production baseline before the cutover is confirmed as `f40b8703c84bc565eac7ea569ee0bbe09040817e` (profile `candidate-f40b870`), with a caveat for the API image: see [Confirmed production baseline](r09-vps-version-evidence.md#confirmed-production-baseline-2026-12-23).

## Pre-cutover gates

Both gates passed before the cutover.

| Gate | Status | Result |
|---|---|---|
| **Gate 1:** aggregate SQL qualification on the production database | **PASS** | The unmodified [aggregate SQL](../rehearsal/recovery-preflight.sql) ran with a temporary least-privilege `NOLOGIN` read-only role, which was cleanly dropped afterwards. It verified 5/5 baseline migrations and found no anomalies, orphaned records or legacy payment mismatches. |
| **Gate 2:** restore and upgrade verification from a real production backup | **PASS** | The target was `8253a5ae0e050fe062e58d38ccde4f24c4b1b711`. 69/69 assertions passed in an isolated Docker internal network with Stripe and email disabled. All three archived production images matched their recorded SHA-256 and image ID on load and on rollback. Migrations went 5/5 → 15/15 → 5/5. The identity fingerprint, table and row fingerprints, uploads and Data Protection key ring were verified. |

Gate 2 recovery measurements:

| Measurement | Result |
|---|---|
| Forward upgrade | about 6 s |
| Full rollback | about 28 s, against a target of at most 15 minutes |
| RPO | 0 within the isolated checkpoint |

These are local timings from the isolated environment, not measurements of the production cutover.

## Production cutover (2026-12-23)

The three conditions that were still open after Gate 2 were met first: a read-only parity preflight of the production configuration and environment, a separate owner approval, and a fresh checkpoint with RPO = 0, taken after a verified writer drain in the cutover window.

| Item | Result |
|---|---|
| Target | `8253a5ae0e050fe062e58d38ccde4f24c4b1b711` |
| Downtime | about 4 minutes |
| Migrations | 5/5 → 15/15 |
| Rollback | not needed |

Read-only checks at +15 minutes and +1 hour both **PASSED**: no container restarts, `5xx` responses, API errors, SMTP sends or `429` responses, and the `postgres` container was not recreated.

Traffic was low, so these checks show stability, not behavior under load.

The fresh cutover checkpoint and the baseline rollback tags are retained for at least 14 days, through 2027-01-06. Restoring that checkpoint loses every write made after the cutover, so a rollback needs a separate owner decision.

<a id="current-production-state-2026-12-28"></a>
<a id="current-production-state-2026-12-30"></a>

## Current production state (2026-12-31)

The cutover above is a historical milestone. As of 2026-12-31 production runs the Storefront from `d417616e5e88b40030df6ffd77d779c8ca8ce14e`, and the API and Web still from `19c871f747511b0ee552ec92f4a7d394b517a6bd`, with 17 migrations, head `20261228111323_AddShippingSettings`. Changes released since the cutover include:

- a shipping address in the profile, checkout and orders (#166), and a configurable shipping fee (#167), with one migration each;
- explicit mappers in place of AutoMapper (#168);
- `AdminNote` is no longer returned to customers, and the API limits anonymous server-rendered Storefront reads per visitor instead of in one shared bucket (#170);
- the upload limits, the Storefront `503` response (#174) and the patched container images (#175) described under [Closed post-R09 hardening](#closed-post-r09-hardening);
- the security response headers of the public Storefront (#178), described under [Post-R09 follow-up](#post-r09-follow-up).

The R09 gates and the cutover checks above do not cover these later releases.

Since 2026-12-28 (`4024c93`, #171), `BlazorShop.API` in production connects to PostgreSQL as the application role `blazorshop_app` instead of the bootstrap superuser role. The new role is not a superuser and owns only the tables in schema `public`: see [Least-privilege database role](production-runbook.md#least-privilege-database-role). This was a configuration change without new images or migrations; production stayed on `426a5e8` at that time. The checks right after the role switch and an overnight soak check on 2026-12-29 were clean, and no rollback was needed. Traffic was low, and the checks did not include a real customer or admin sign-in or an order.

### Release `19c871f` (2026-12-29)

| Item | Result |
|---|---|
| Cutover | 2026-12-29 20:43 UTC; the API, Storefront and Web images were replaced, and the `postgres` container was neither recreated nor restarted |
| Downtime | 23.9 s |
| Migrations | 0 new, 17 in total |
| Database role | `blazorshop_app`, `rolsuper=f` |
| Database backup | `pg_dump` taken before the cutover and read back in full; SHA-256 starts with `eca030e299bb`; kept on the production host |
| Rollback | not needed; the image tags `rollback-426a5e8` and `rollback-a435e86` are retained |

### Storefront release `d417616` (2026-12-31)

| Item | Result |
|---|---|
| Cutover | 2026-12-31 00:01:50 UTC; only the Storefront image was replaced (`26ca1c763cf1` → `c00f623a9f1b`) |
| Unchanged | the `api` and `web` containers still run `19c871f`; they and the `postgres` container were neither recreated nor restarted |
| Downtime | 2.2 s for the Storefront, 0 s for the Web |
| Migrations | 0 new, still 17 in total |
| Rollback | not needed; the image tag `rollback-19c871f` is retained |

### Overnight soak check (2026-12-30)

The owner accepted this check as **PASS, with a host-reboot exception**. It covers 2026-12-29 20:44 to 2026-12-30 14:08 UTC in two parts, not one continuous run: about 10 hours before a reboot of the VPS host and about 7.5 hours after it.

- **Application:** the logs show 0 `5xx` responses, `429` responses, AutoMapper warnings and nginx errors. The Web security headers passed on 7/7 routes right after the cutover and again after the reboot.
- **Host reboot:** the host stopped without a clean shutdown between 06:35 and 06:40 UTC on 2026-12-30. The owner confirmed from a Contabo email notice that this reboot was scheduled host maintenance by Contabo. All four containers started again without intervention, and the API was ready at 06:41:51 UTC.
- **Database:** PostgreSQL completed its automatic crash recovery. The `postgres` container is the same one, but its `StartedAt` is now `2026-12-30T06:41:16Z`. Afterwards 26/26 tables were readable in full, there were 0 invalid indexes, and the migration history was unchanged.

Traffic was low. The checks did not include a real customer or admin sign-in, an accepted image upload or an order in production.

### Closed post-R09 hardening

These items were not part of the cutover. All of them are live since `19c871f`:

- **Closed (#174):** the upload limits are aligned. The UI and the API accept files of up to 5 MiB, and the Web proxy and the API accept upload requests of up to 6 MiB. Each demo session also has a total upload quota of 25 MiB.
- **Closed (#174):** when its API circuit breaker is open, the Storefront returns a controlled `503` with `Retry-After: 600`. This was verified in tests and locally with the release images, not in production.
- **Closed (#175):** the `api`, `storefront` and `web` images have 0 Critical, 0 High and 0 fixable Medium findings in Trivy `0.76.2`, scanned on 2026-12-29. The API and Storefront images each still have 35 Medium findings without an available fix.

### Post-R09 follow-up

This item is outside the R09 scope and was tracked separately:

- **Closed (#178):** the public Storefront (`shop.unrealbg.com`) sends its security headers since `d417616`. Public HTTPS `GET` requests through Caddy returned each of these headers exactly once, with the exact value, on all 8 checked routes (`200`, `302` and `404` responses):
  - `X-Content-Type-Options: nosniff`
  - `X-Frame-Options: DENY`
  - `Referrer-Policy: strict-origin-when-cross-origin`
  - `Permissions-Policy: camera=(), geolocation=(), microphone=(), payment=(), usb=()`
  - `Strict-Transport-Security: max-age=31536000`

A headless browser found no JavaScript, CSP or unexpected console errors on the Storefront home, catalog, product and `404` pages. About 4 minutes after the cutover, the Storefront and API logs showed 0 `5xx` and 0 `429` responses. Traffic was low and came mostly from these checks, which did not include a live sign-in, cart or order.

## Rollback image requirement

The API image that production ran before the cutover was built before `94fa210` and `f40b870` were committed, and its exact source is not proven. Rollback to the baseline must therefore not depend on a rebuild:

1. **Done:** the exact API, Storefront and Web images that production ran before the cutover are archived in the restricted private ops store, identified by image ID.
2. **Done:** the archive hashes are recorded, and the image IDs matched the recorded ones when Gate 2 loaded the archives.
3. **Still binding:** roll back by starting those verified archived images with the restored cutover checkpoint. An API image rebuilt from `f40b870` or `5c4f55d` does not satisfy this requirement.

The "unknown image provenance" stop criterion below is therefore **cleared** for the pre-cutover images. The archives prove which images a rollback starts, not which source the API image was built from.

## Recovery evidence

The [staging rehearsal](staging-upgrade-restore-rehearsal.md) runs both reviewed five-migration baseline profiles against the selected target. The recovery qualification adds a loopback TLS edge, a maintenance write denial, database-client drain, an aggregate SQL preflight, and a checkpoint manifest. It archives the three reconstructed baseline images and Compose input, checks hashes for the DB and volume archives, removes the original image tags, and reloads the images without a rebuild. Recovery starts the verified images against the restored database and the restored uploads and key ring. It uses the recovered Compose input.

The isolated refusal cases are a baseline restart before the migration, a target startup with a deliberately invalid database login, and a restore after target writes and external synthetic events. The failed login is a startup failure before EF applies changes. For failure after a committed migration, the recovery boundary is already crossed. Keep the edge closed, stop writers, preserve upgraded state and determine the last committed migration. Restore the pre-cutover checkpoint or choose recover-forward with the owner. An image-only reversal or a narrow archive migration downgrade cannot recover the full checkpoint.

Reports retain elapsed milliseconds, hashes, image IDs, synthetic aggregate counts and assertion outcomes. Archives and temporary credentials remain in the runner's runtime directory. Timings cover a small synthetic fixture and exclude real traffic, transfer, recovery approvals, and production capacity. The separately authorized [Gate 2](#pre-cutover-gates) run covers a real production backup.

## Proposed production evidence collection

Obtain separate written approval for the exact host, services, role, command list and evidence destination before any connection. The first session is read-only and produces metadata only.

1. Identify the exact Compose project and containers through the approved service inventory. Read each container's image ID using a narrow formatted inspect. Read only image IDs, creation timestamps, platform, RepoDigests and the OCI source/revision labels from image metadata. Record each digest type. Verify mount names and destinations without reading contents or dumping the container environment.
2. Compare the IDs and migration catalog to prior evidence. Look up an existing protected original image export or immutable registry reference, verified backup manifest and provenance. Record archive hash, source-to-image evidence, retention and recovery access. If an original image must be exported, stop and request separate authorization for the export and its protected destination.
3. With an approved read-only database role, run [the aggregate SQL](../rehearsal/recovery-preflight.sql) against the identified database and schema. Retain output in the restricted evidence store. Share only approval status or non-sensitive aggregate conclusions. The expected history is the five migration IDs of the confirmed baseline before the cutover, the fifteen of `8253a5a` right after it, and the seventeen of `426a5e8`, `19c871f` and `d417616` as of 2026-12-31. Do not run the script as a substitute for identifying the database.
4. Collect existence and access attestations for the protected deployment inputs, database, uploads, key ring and rollback images. Keep connection strings, rendered Compose environments, key material, user data and dumps out of GitHub Actions. Stop on changed identity, missing required artifacts, unapproved scope or unsafe outputs.

## Aggregate SQL and stop criteria

The query starts a repeatable-read, read-only transaction with bounded statement and lock timeouts. It handles the five-migration baseline schema and the upgraded schema, which has seventeen migrations as of 2026-12-28. It does not inspect the shipping columns that the last two migrations add. It emits counts, not individual users, orders or values. Missing historical currency or provider fields are reported explicitly. Review authoritative currency and provider evidence separately.

| Signal | Before a production cutover |
|---|---|
| Unknown or incomplete migration history, unexpected schema shape, query error or timeout | STOP. Identify the database and migration state, then repeat with the approved read-only role. |
| Orphaned roles, unexpected administrator counts or missing legitimate admin access | STOP. Validate approved privileged accounts and the session policy. |
| Negative stock, nonzero variant parent quantity, missing catalog reference, negative or nonfinite prices/totals, invalid line quantity or overlong legacy statuses | STOP. Quantify affected records privately and obtain an approved mapping or separate remediation. |
| Missing or non-EUR legacy currency proof, legacy Paid without provider evidence, unrecognized status, unsettled transaction or ambiguous archive state | STOP. Establish approved mappings, reconcile provider state and confirm the expected archive counts. |
| Incomplete checkpoint, mismatched digests, unknown image provenance or unverified restore | STOP. Recover the protected checkpoint in a separate namespace and verify baseline binaries, migration IDs, grants, role and session behavior, uploads and keys. |

Before the cutover, Gate 1 found no anomalies, and "unknown image provenance" was cleared by the [verified image archives](#rollback-image-requirement). All criteria still apply to any later cutover and its fresh checkpoint.

Use an owner-approved off-host checkpoint tied to the writer drain. In the restore namespace, verify the manifest before creating new volumes, restore the DB with approved roles and grants, restore files with matching owners and modes, and start the exact rollback image IDs with the recovered configuration. Verify the migration IDs recorded with the checkpoint (five for the R09 cutover checkpoint), session policy, uploads and private smoke. Keep the upgraded state and a separate reconciliation ledger. A payment or SMTP delivery after the checkpoint may survive a database rollback. Confirm what was already delivered before any replay and obtain an owner decision on affected writes, sessions, RPO, RTO and the maintenance window.

See the [production runbook](production-runbook.md), [archive cutover](legacy-checkout-archive.md), and [VPS baseline evidence guide](r09-vps-version-evidence.md).
