# R09 production recovery qualification

R09 remains **PARTIALLY VERIFIED**. On 2026-12-23 the owner accepted both gates below as **PASS**. Production release and deployment remain **NO-GO**, pending the items under [Still required before a deployment](#still-required-before-a-deployment). The hosted rehearsal uses synthetic data, localhost edge traffic and reconstructed baseline images. Gate 2 used a real production backup and the archived production images.

The production baseline is confirmed as `f40b8703c84bc565eac7ea569ee0bbe09040817e` (profile `candidate-f40b870`), with a caveat for the API image: see [Confirmed production baseline](r09-vps-version-evidence.md#confirmed-production-baseline-2026-12-23).

## Remaining gates

Both gates have passed. That does not approve a deployment.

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

These are local timings from the isolated environment, not measurements of a production cutover.

### Still required before a deployment

Deployment stays **NO-GO** pending all three:

1. a read-only parity preflight of the production configuration and environment;
2. a separate owner approval of the cutover;
3. a fresh checkpoint with RPO = 0, taken after a verified writer drain during the actual cutover window. The Gate 2 checkpoint does not replace it.

## Rollback image requirement

The running API image was built before `94fa210` and `f40b870` were committed, and its exact source is not proven. Rollback must therefore not depend on a rebuild:

1. **Done:** the exact API, Storefront and Web images that production runs are archived in the restricted private ops store, identified by image ID.
2. **Done:** the archive hashes are recorded, and the image IDs matched the recorded ones when Gate 2 loaded the archives.
3. **Still binding:** roll back by starting those verified archived images with the restored checkpoint. An API image rebuilt from `f40b870` or `5c4f55d` does not satisfy this requirement.

The "unknown image provenance" stop criterion below is therefore **cleared** for the images that production runs now. The archives prove which images a rollback starts, not which source the API image was built from. If production images change before the cutover, the criterion applies again until the new images are archived and verified.

## Recovery evidence

The [staging rehearsal](staging-upgrade-restore-rehearsal.md) runs both reviewed five-migration baseline profiles against the selected target. The recovery qualification adds a loopback TLS edge, a maintenance write denial, database-client drain, an aggregate SQL preflight, and a checkpoint manifest. It archives the three reconstructed baseline images and Compose input, checks hashes for the DB and volume archives, removes the original image tags, and reloads the images without a rebuild. Recovery starts the verified images against the restored database and the restored uploads and key ring. It uses the recovered Compose input.

The isolated refusal cases are a baseline restart before the migration, a target startup with a deliberately invalid database login, and a restore after target writes and external synthetic events. The failed login is a startup failure before EF applies changes. For failure after a committed migration, the recovery boundary is already crossed. Keep the edge closed, stop writers, preserve upgraded state and determine the last committed migration. Restore the pre-cutover checkpoint or choose recover-forward with the owner. An image-only reversal or a narrow archive migration downgrade cannot recover the full checkpoint.

Reports retain elapsed milliseconds, hashes, image IDs, synthetic aggregate counts and assertion outcomes. Archives and temporary credentials remain in the runner's runtime directory. Timings cover a small synthetic fixture and exclude real traffic, transfer, recovery approvals, and production capacity. The separately authorized [Gate 2](#remaining-gates) run covers a real production backup.

## Proposed production evidence collection

Obtain separate written approval for the exact host, services, role, command list and evidence destination before any connection. The first session is read-only and produces metadata only.

1. Identify the exact Compose project and containers through the approved service inventory. Read each container's image ID using a narrow formatted inspect. Read only image IDs, creation timestamps, platform, RepoDigests and the OCI source/revision labels from image metadata. Record each digest type. Verify mount names and destinations without reading contents or dumping the container environment.
2. Compare the IDs and migration catalog to prior evidence. Look up an existing protected original image export or immutable registry reference, verified backup manifest and provenance. Record archive hash, source-to-image evidence, retention and recovery access. If an original image must be exported, stop and request separate authorization for the export and its protected destination.
3. With an approved read-only database role, run [the aggregate SQL](../rehearsal/recovery-preflight.sql) against the identified database and schema. Retain output in the restricted evidence store. Share only approval status or non-sensitive aggregate conclusions. Use the five migration IDs of the confirmed baseline as the expected history. Do not run the script as a substitute for identifying the database.
4. Collect existence and access attestations for the protected deployment inputs, database, uploads, key ring and rollback images. Keep connection strings, rendered Compose environments, key material, user data and dumps out of GitHub Actions. Stop on changed identity, missing required artifacts, unapproved scope or unsafe outputs.

## Aggregate SQL and stop criteria

The query starts a repeatable-read, read-only transaction with bounded statement and lock timeouts. It checks the five- and fifteen-migration schema shapes and emits counts, not individual users, orders or values. Missing historical currency or provider fields are reported explicitly. Review authoritative currency and provider evidence separately.

| Signal | Before a production cutover |
|---|---|
| Unknown or incomplete migration history, unexpected schema shape, query error or timeout | STOP. Identify the database and migration state, then repeat with the approved read-only role. |
| Orphaned roles, unexpected administrator counts or missing legitimate admin access | STOP. Validate approved privileged accounts and the session policy. |
| Negative stock, nonzero variant parent quantity, missing catalog reference, negative or nonfinite prices/totals, invalid line quantity or overlong legacy statuses | STOP. Quantify affected records privately and obtain an approved mapping or separate remediation. |
| Missing or non-EUR legacy currency proof, legacy Paid without provider evidence, unrecognized status, unsettled transaction or ambiguous archive state | STOP. Establish approved mappings, reconcile provider state and confirm the expected archive counts. |
| Incomplete checkpoint, mismatched digests, unknown image provenance or unverified restore | STOP. Recover the protected checkpoint in a separate namespace and verify baseline binaries, migration IDs, grants, role and session behavior, uploads and keys. |

As of 2026-12-23, Gate 1 found no anomalies, and "unknown image provenance" is cleared by the [verified image archives](#rollback-image-requirement). All criteria still apply to the actual cutover and its fresh checkpoint.

Use an owner-approved off-host checkpoint tied to the writer drain. In the restore namespace, verify the manifest before creating new volumes, restore the DB with approved roles and grants, restore files with matching owners and modes, and start the exact rollback image IDs with the recovered configuration. Verify five migration IDs, session policy, uploads and private smoke. Keep the upgraded state and a separate reconciliation ledger. A payment or SMTP delivery after the checkpoint may survive a database rollback. Confirm what was already delivered before any replay and obtain an owner decision on affected writes, sessions, RPO, RTO and the maintenance window.

See the [production runbook](production-runbook.md), [archive cutover](legacy-checkout-archive.md), and [VPS baseline evidence guide](r09-vps-version-evidence.md).
