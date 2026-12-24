# Production deployment and operations

This directory carries the production topology assets for ManufacturingWorks: a Helm chart for API, Web, background worker, migrations, shared Data Protection storage, disruption budgets, autoscaling, ingress, monitoring rules, and an encrypted database backup job, plus the backup and recovery runbook in [`backup/DR_RUNBOOK.md`](backup/DR_RUNBOOK.md).

The single-node root `docker-compose.yml` remains a development profile and does not satisfy the availability target.

## Topology

The chart deploys:

| Workload | Replicas (default) | Role |
|---|---|---|
| `api` Deployment | 3 (HPA 3–12) | Stateless HTTP API; `BackgroundWorkers__Enabled=false` |
| `web` Deployment | 3 (HPA 3–12) | Stateless Blazor Server front end; persistent cookie key ring |
| `worker` Deployment | 1 | Singleton periodic module workers (`BackgroundWorkers__Enabled=true`) |
| `migrate` Job | pre-install / pre-upgrade hook | Runs the API image with `--migrate-only` before new pods |
| `postgres-backup` CronJob | daily logical dump | Encrypted S3 upload; supplement to database PITR |

Why a separate worker: periodic services such as scheduled MRP, reservation expiry, reconciliation, retention, provisioning consumption, and inbox processing are not leader-elected across API replicas. Running them in exactly one worker pod prevents duplicated periodic work. Keep `replicaCount.worker: 1`; add database leader election before increasing it.

The API Deployment disables background workers through the `BackgroundWorkers__Enabled` configuration switch. API and worker pods share the attachment volume and API Data Protection key ring. Web uses its own persistent Data Protection key ring so every Web replica can decrypt the `mw_auth` cookie.

The chart also creates PodDisruptionBudgets (`minAvailable: 2` for API and Web), zone/hostname topology spread constraints, rolling updates (`maxUnavailable: 0`, `maxSurge: 1`), graceful pre-stop draining, non-root read-only containers, and startup/readiness/liveness probes. `GET /health/live` is database-independent; `GET /health/ready` and `/health/startup` verify all nine module schemas and pending migrations.

## Prerequisites

The chart assumes these are provided and operated outside the application:

- A Kubernetes 1.28+ cluster spanning at least three failure domains and nodes with capacity for three API, three Web, and one worker pod during normal operation.
- A Kubernetes CSI storage class that supports `ReadWriteMany` and encryption at rest for:
  - attachments (`Storage__AttachmentRoot`),
  - API Data Protection keys (`DataProtection__KeysPath`),
  - Web Data Protection keys (`DataProtection__KeysPath`).
- A production PostgreSQL 17 service with synchronous replication, automated failover, encrypted off-site backups/PITR, and an HA/SLA commitment. The chart does not deploy PostgreSQL. Required connection string: `ConnectionStrings__Platform`.
- An ingress controller compatible with nginx annotations (TLS termination, WebSocket/HTTP upgrade, sticky cookie affinity for Web) and certificates for the API and Web hosts (cert-manager or externally managed TLS secret).
- An image registry and built images for `Dockerfile` (API/worker/migration) and `Dockerfile.web` (Web).
- A secret manager or external-secrets pipeline creating the Kubernetes secrets below; no secret values belong in source control or values files.
- An S3-compatible backup bucket with lifecycle retention and server-side KMS encryption, plus WAL archiving/PITR configured at the database layer. The CronJob supplies a daily logical base dump, not the 5-minute RPO mechanism.
- A log/metrics/alerting backend. The chart can render PrometheusRule alerts when `monitoring.enabled=true`, but the application currently emits structured JSON logs, not a Prometheus metrics endpoint. Provide collectors/exporters for ingress, Kubernetes, PostgreSQL, and backup freshness metrics.

## Secrets

Create namespace `manufacturingworks` and secret `manufacturingworks-secrets` with these keys (defaults in `values.yaml`):

| Key | Required | Use |
|---|---|---|
| `ConnectionStrings__Platform` | yes | PostgreSQL connection string for all module schemas |
| `Auth__SigningKey` | yes | JWT HMAC signing key; rotating it invalidates active sessions |
| `Bootstrap__Email` | first install | Initial platform operator email when bootstrapping an empty installation; remove after bootstrap |
| `Bootstrap__Password` | first install | Initial platform operator password; remove after bootstrap |

Create `manufacturingworks-backup-secrets` for the backup CronJob:

| Key | Required | Use |
|---|---|---|
| `DATABASE_URL` | yes | PostgreSQL URI used by `pg_dump` |
| `AWS_ACCESS_KEY_ID` | yes unless using pod identity/IRSA | S3 upload credential |
| `AWS_SECRET_ACCESS_KEY` | yes unless using pod identity/IRSA | S3 upload credential |
| `AWS_DEFAULT_REGION` | yes | S3 region |

Prefer workload identity/IRSA for S3 access in production and replace the static AWS secret keys. Keep backup and application credentials in separate secrets. The backup CronJob uses its own dedicated secret; application pods never receive backup credentials.

On an empty database, startup creates the initial platform operator from `Bootstrap__Email` and `Bootstrap__Password` before the first request; provide both for the first deployment, sign in, then rotate or remove them. Concurrent replicas serialize this bootstrap through a database advisory lock.

Example shape (placeholders only; populate from your secret manager):

```yaml
apiVersion: v1
kind: Secret
metadata:
  name: manufacturingworks-secrets
  namespace: manufacturingworks
type: Opaque
stringData:
  ConnectionStrings__Platform: "Host=REPLACE;Port=5432;Database=manufacturingworks;Username=REPLACE;Password=REPLACE;SSL Mode=Require"
  Auth__SigningKey: "REPLACE_WITH_A_LONG_RANDOM_SIGNING_KEY"
```

## Install and upgrade

1. Build and push the API and Web images from the repository root, then set `images.api.repository`/`tag` and `images.web.repository`/`tag` (or pass `--set`).
2. Create the namespace, application secret, backup secret, and TLS secret outside the chart.
3. Review `values.yaml`: ingress hosts, storage class and sizes, image tags, inbound CIDR/source-IP behavior, and autoscaling limits.
4. Install:

```bash
helm upgrade --install mw deploy/helm/manufacturingworks \
  --namespace manufacturingworks --create-namespace \
  --values deploy/helm/manufacturingworks/values.yaml \
  --wait --timeout 15m
```

The chart's pre-install/pre-upgrade migration Job runs `dotnet ManufacturingWorks.Api.dll --migrate-only`, applies pending migrations for all nine schemas, and exits. It uses the new image and configuration before Deployment rollout. `--wait` waits for hooks and workloads.

5. Subsequent releases use the same command. Migrations must remain expand/contract so old and new pods can coexist during a rolling update. Do not run application migrations from every API pod; production API instances do not auto-migrate.

6. Verify readiness and rollout:

```bash
kubectl -n manufacturingworks get pods,svc,ingress,jobs
kubectl -n manufacturingworks get deploy
kubectl -n manufacturingworks rollout status deploy/mw-manufacturingworks-api
kubectl -n manufacturingworks rollout status deploy/mw-manufacturingworks-web
kubectl -n manufacturingworks rollout status deploy/mw-manufacturingworks-worker
```

## Ingress and Blazor Server details

The Web ingress carries nginx sticky-session annotations (`affinity: cookie`, session cookie hash) and long read/send timeouts for the Blazor Server WebSocket circuit. Keep sticky affinity on the ingress (or equivalent at your edge proxy); a browser that switches Web replicas mid-circuit will reconnect with a new circuit, so session routing must be stable. The API ingress does not require stickiness.

The Web cookie is `Secure` outside Development. TLS must terminate at the ingress or a trusted edge proxy. The API and Web trust their in-cluster Service addresses, not public traffic; restrict ingress and egress with network policy or a service mesh as appropriate. If your ingress terminates TLS, ensure the edge forwards trusted `X-Forwarded-*` headers and preserves client source addresses for anonymous rate limiting and audit logs.

The API Service is internal (`http://<fullname>-api:8080`); the Web host reaches it there. The public API ingress is for external integration clients. Both hosts need TLS 1.2+ certificates.

## Scaling and continuity rules

- Keep API replicas at or above 2; the HPA default minimum is 3. Keep Web at or above 2 so an eviction leaves a serving replica.
- Keep the worker at exactly 1 replica. Its Deployment uses `Recreate` to avoid two periodic worker processes during rollout. Outbox rows, inbox rows, and database state survive the brief worker gap.
- Keep `terminationGracePeriodSeconds` sufficient for the host's 30-second shutdown timeout plus in-flight requests; the default is 60 seconds with a 10-second pre-stop delay.
- Data Protection keys must be shared across replicas of the same host (API and worker share the API key ring; all Web replicas share the Web key ring) and preserved across releases. Losing them breaks encrypted provider credentials/tax registrations or all Web cookies.
- Use workload identity/service accounts and restrict network egress to PostgreSQL, outbound hosted-checkout payment providers (`app.sandbox.midtrans.com`, `app.midtrans.com`, `api.xendit.co`, `api-sandbox.doku.com`, `api.doku.com`), and backup storage. Direct BCA Virtual Account for Biller is inbound only from BCA to the public API endpoints under `/api/v1/integration/payments/bca`, so no BCA host is required in egress allowlists; expose those anonymous SNAP endpoints through the public API ingress with TLS and rate protection. The existing Data Protection key ring is stored on a mounted volume; make sure the storage class encrypts volumes at rest and back up the key rings securely.

## Backup and disaster recovery

See [`backup/DR_RUNBOOK.md`](backup/DR_RUNBOOK.md). Summary:

- RPO target ≤5 minutes relies on PostgreSQL WAL archiving or managed PITR; the daily `pg_dump` CronJob alone does not meet it.
- RTO target ≤15 minutes requires automated database failover, tested DNS/connection-string cutover, pre-built images, and an exercised restore runbook.
- Run and record restore drills on a schedule; do not treat an untested backup as a backup.
- Encrypt database volumes, backups, and Data Protection key volumes at rest; follow the retention policy for audit/financial data.

## Observability and alerts

`monitoring.enabled=false` by default because Prometheus Operator CRDs are environment-specific. Enable it when the cluster has kube-state-metrics, ingress-nginx metrics, PostgreSQL exporter/replication lag metrics, and a backup freshness exporter. Adjust `monitoring.replicationLagMetric` and `monitoring.backupAgeMetric` to match your exporters.

The bundled rules cover unavailable API/Web replicas, restart storms, ingress 5xx ratio, ingress p95 latency, replication lag, and stale backups. The backup freshness alert needs a collector that records successful backup timestamps; the database logical CronJob in this chart does not emit Prometheus metrics by itself. The application currently emits structured JSON logs with correlation IDs; ship them to a searchable 30-day log store and add a metrics exporter or OpenTelemetry collector before relying on application-level latency/error alerts.

## Remaining external launch gates

These are not satisfied by applying the chart and must be closed before claiming production availability:

1. Provision the multi-zone cluster, HA PostgreSQL service, encrypted object storage, TLS certificates, DNS, and secret management; verify provider SLAs and actual failover behavior.
2. Configure PostgreSQL synchronous replication, WAL archiving/PITR, backup retention, and perform a timed restore drill meeting RPO ≤5 min and RTO ≤15 min.
3. Run explicit load and failure tests for availability, including node/zone drain, rolling upgrade, database failover, ingress failure, and worker restart. Confirm no dropped requests and measure real SLOs; a chart alone cannot prove 99.99999%.
4. Configure a trusted edge/ingress with TLS 1.2+, WAF/rate protection, client source-IP forwarding, and sticky Web affinity; verify `mw_auth` cookies are `Secure`.
5. Wire logs, metrics, dashboards, and alerts to your observability stack; verify paging for availability, 5xx, latency, replication lag, and backup freshness.
6. Create and rotate production secrets through your secret manager; remove static AWS keys in favor of workload identity; back up and test restoration of Data Protection key rings.
7. Set `Api:PublicUrl` to the public API base so provider settings display public callback URLs, configure production Midtrans, Xendit, DOKU, or direct BCA credentials per Indonesian legal entity, restrict egress, register the corresponding provider callback URLs in each provider dashboard, and register `{Api:PublicUrl}/api/v1/integration/payments/bca` as the BCA endpoint base URL with the company code, client ID, client secret, and BCA public key; complete each provider's production activation or certification process and test a sandbox settlement end to end before switching to live keys.
8. Record the production certification status and account limits for each enabled payment provider (per-transaction, daily, channel and callback limits plus any IP allowlist or registered callback path). The application restricts online collection to open whole-rupiah IDR invoices with the documented QRIS and virtual-account banks, verifies callbacks with the stored secret, and enforces BCA SNAP's five-minute timestamp window and 900-second access tokens; confirm provider-side limits and callback endpoints fit the tenant's operating volume.
9. Complete security hardening, dependency/container scanning, backup/restore and incident runbooks, and any required Indonesian or Singapore regulatory reviews before launch.
