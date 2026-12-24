# Disaster recovery runbook

Targets: **RPO ≤ 5 minutes** and **RTO ≤ 15 minutes** for the production manufacturing workspace. These targets depend on PostgreSQL WAL archiving/PITR, synchronous database replication, encrypted object storage, prebuilt images, and the procedures below being rehearsed. The daily logical CronJob is a safety net, not the mechanism that meets the 5-minute RPO.

## Recovery assets

| Asset | Where it lives | Backup mechanism | Recovery need |
|---|---|---|---|
| All nine module schemas and data | PostgreSQL 17 HA cluster | Provider continuous backup/PITR or self-managed WAL archive to object storage, plus daily `pg_dump` CronJob | Restore to a new cluster or PITR instance |
| Daily logical dump | S3-compatible bucket, server-side KMS encryption | `templates/backup-cronjob.yaml` | `pg_restore` into a clean database |
| API and worker Data Protection key ring | RWX encrypted PVC mounted at `/data/dp-keys` | Volume snapshots and/or copied backup to encrypted bucket | Restore before API/worker start |
| Web Data Protection key ring | Separate RWX encrypted PVC mounted at `/data/dp-keys` | Volume snapshots and/or copied backup to encrypted bucket | Restore before Web starts |
| Attachments | RWX encrypted PVC mounted at `/data/attachments` | Volume snapshots or object-store backup | Restore alongside the database |
| Kubernetes manifests and values | Git plus release values | Git history; secret values in secret manager | Reconcile with Helm |
| Secrets | Secret manager/external-secrets | Secret manager replication and backup | Recreate `manufacturingworks-secrets` and `manufacturingworks-backup-secrets` |
| Container images | Registry | Immutable tags, registry replication | Pull prebuilt tested digests |

Backups and their bucket must be in a separate failure domain/account where possible, with lifecycle retention long enough for the business and statutory retention period (Indonesian records retention is 10 years; configure tenant retention and accounting/audit retention before relying on it). Restrict restore permissions to break-glass operators.

## Backup verification

1. Confirm the PostgreSQL service is archiving WAL continuously and reports a recovery window of at least the required retention. Monitor archive failures; a failed WAL archive breaches RPO immediately.
2. Confirm the daily CronJob succeeds:
   ```bash
   kubectl -n manufacturingworks get cronjob mw-manufacturingworks-postgres-backup
   kubectl -n manufacturingworks get jobs --selector=app.kubernetes.io/component=backup
   kubectl -n manufacturingworks logs job/<backup-job-name>
   ```
3. Confirm an object exists in the bucket and is encrypted with the expected KMS key.
4. Snapshot both Data Protection key-ring volumes and the attachments volume on a schedule independent of pod lifecycle. Confirm snapshots complete and are encrypted.
5. Record the last successful base backup, last archived WAL, and last key-ring/attachment snapshot in the operations log. The `ManufacturingWorksBackupStale` alert must be wired to a collector that publishes the timestamp; verify it pages on a test stale value.

## PostgreSQL point-in-time restore (primary path)

Use the database provider's PITR/failover tooling or your self-managed PostgreSQL restore procedure. Keep these app-side steps identical across providers.

1. Declare the incident and freeze changes: scale API/Web/worker Deployments to zero or block ingress to stop writes. Do not let a worker or API pod connect to a half-restored database.
   ```bash
   kubectl -n manufacturingworks scale deploy/mw-manufacturingworks-api --replicas=0
   kubectl -n manufacturingworks scale deploy/mw-manufacturingworks-web --replicas=0
   kubectl -n manufacturingworks scale deploy/mw-manufacturingworks-worker --replicas=0
   ```
2. Restore PostgreSQL to a new instance/cluster at a target timestamp before the damage (RPO boundary). Do not overwrite the only existing cluster or backups.
3. Point `ConnectionStrings__Platform` in the secret manager to the restored instance. Ensure SSL mode and credentials are correct.
4. Restore API and Web Data Protection key rings from snapshots if the cluster/volumes were lost. The key rings must match the restored database; restore them with restrictive file permissions and the same `fsGroup` expectations.
5. Restore attachments to the RWX volume if lost. Keep the restore atomic with the database timestamp; orphaned or missing attachments are visible in audit records.
6. Run migrations as a one-shot Job (the chart hook runs on upgrade, or create a Job from the API image with `--migrate-only` and the application secret/config). Do not skip migrations if the restored backup predates the current release.
7. Start the worker first, then API, then Web. Verify health:
   ```bash
   kubectl -n manufacturingworks get pods
   kubectl -n manufacturingworks port-forward svc/mw-manufacturingworks-api 8080:8080
   curl -fsS http://localhost:8080/health/startup
   curl -fsS http://localhost:8080/health/ready
   ```
8. Smoke test sign-in, stock list, one read-only report, webhook/outbox health, and a balanced trial balance. Confirm no pending migrations and no unexpected audit gaps.
9. Re-enable ingress only after checks pass. Record actual recovery point and recovery time against the RPO/RTO targets.

## Logical dump restore (fallback for corruption or small deployments)

Use when PITR is unavailable or a clean logical restore is required. Expect data loss to the dump time; this path does not satisfy RPO ≤ 5 minutes by itself.

1. Scale API, Web, and worker to zero.
2. Provision an empty PostgreSQL 17 database and role.
3. Download the latest dump from the bucket and verify its size/checksum with `aws s3 cp`/`aws s3api`.
4. Restore:
   ```bash
   pg_restore --clean --if-exists --no-owner --no-privileges \
     --dbname="$TARGET_DATABASE_URL" manufacturingworks.dump
   ```
   Use `--single-transaction` where appropriate; ensure the restore session has the needed permissions.
5. Update `ConnectionStrings__Platform`, restore Data Protection key rings and attachments, run migrations, then start worker/API/Web as above.
6. Verify row counts and key reports, then resume traffic.

## Data Protection keys and attachments

- Treat key rings as secrets: restrict read access, encrypt the volumes at rest, and keep snapshots in a protected backup location.
- Losing the API key ring can make encrypted provider credentials/tax identity values unreadable; losing the Web key ring signs out all Web users but does not corrupt accounting data.
- Restore the API key ring before the worker starts so background jobs can decrypt provider credentials during startup or first job.
- If attachments are restored to a different timestamp than the database, reconcile using the audit trail and attachment metadata; do not delete orphaned files until reviewed.

## Planned failover and maintenance

1. Prefer database provider automated failover; verify application pods reconnect after the connection string/DNS endpoint stabilizes.
2. For cluster upgrades, drain one node/zone at a time and wait for PDBs and readiness before continuing. API/Web rolling updates keep `maxUnavailable: 0`. The worker is a single replica and intentionally restarts with `Recreate`; outbox/inbox rows offload and resume.
3. Before a maintenance window, verify backups and PITR archiving, freeze hazardous jobs, and communicate the window. Do not pause WAL archiving.
4. After failover, confirm replication is healthy, record lag, and run a read/write smoke test including one idempotent create and one report.

## Restore drill checklist

Run at least quarterly and before launch; record evidence.

- [ ] Restore PostgreSQL to a new cluster via PITR to a timestamp within the last 5 minutes; record data loss window.
- [ ] Restore daily logical dump into a clean database and verify `pg_restore` completes.
- [ ] Restore both Data Protection key rings and attachments; verify Web cookie validity and encrypted provider credential decryption.
- [ ] Deploy the restored stack with the current images; confirm migrations and health endpoints.
- [ ] Sign in, create a test stock/document action with `Idempotency-Key`, verify balanced accounting and outbox records.
- [ ] Measure elapsed time from declaration to serving traffic; require ≤ 15 minutes.
- [ ] Confirm alerts fired and resolved; review logs/traces for the drill.
- [ ] Record drill date, operator, RPO/RTO achieved, defects, and owners in the operations log.

## Launch gates for availability

The Helm chart cannot prove 99.99999% availability. Before claiming it, complete load/failure tests (zone, node, pod, ingress, database failover, worker restart), verify provider SLAs, validate multi-replica database/session behavior, configure trusted edge forwarding and WAF, wire metrics/logs/alerts, and confirm the backup freshness and replication lag alerts actually page. If measured availability or provider SLAs cannot support the target, report the measured SLO honestly rather than promising an unverified number.
