# ASISYA Technical Assessment

## 1. Project overview

A product catalog with an authenticated REST API and a React application. Use the web UI to create categories with optional pictures, manage products, and browse the catalog with server-side search, filtering, sorting, and pagination. Generate up to 100,000 products in one request or submit a background job and track it in the UI.

## 2. Technology stack

- **Backend:** .NET 10 LTS, ASP.NET Core, EF Core, Npgsql, PostgreSQL 17, and JWT bearer authentication.
- **Frontend:** React, TypeScript, Vite, and Nginx (static hosting and same-origin `/api` proxy).
- **Background processing:** .NET Worker Service, RabbitMQ, and Redis.
- **Delivery and testing:** Docker Compose, GitHub Actions, xUnit, Testcontainers, and Cypress.

## 3. Architecture and key technical decisions

```mermaid
flowchart LR
    Browser -->|React SPA and API requests| Web[Nginx]
    Web -->|/api| API[ASP.NET Core API]
    API -->|Catalog, jobs and outbox| DB[(PostgreSQL)]
    DB -->|Pending outbox entries| Worker[.NET worker]
    Worker -->|Publish| Queue[RabbitMQ]
    Queue -->|Deliver jobs| Worker
    Worker -->|Bulk insert and job completion| DB
    API -->|Cache and shared quotas| Redis[(Redis)]
    Worker -->|Invalidate cache| Redis
```

The API keeps HTTP, application use cases, domain rules, and infrastructure separate. PostgreSQL is the source of truth; EF Core manages the schema and regular catalog writes. For bulk generation, Npgsql streams rows with PostgreSQL binary `COPY` in one transaction, avoiding per-row inserts and EF change tracking.

For background jobs, the API stores the job and its outbox entry in the same transaction and returns `202 Accepted`. The worker publishes the entry to RabbitMQ, consumes the job, and commits the bulk insert and completion status together. Processing is idempotent, with bounded retries and dead-letter handling. Redis caches selected catalog reads and shares rate limits across API instances; the worker invalidates cached lists after a bulk commit.

## 4. Repository structure

- [`apps/catalog-api/`](apps/catalog-api/) — API, application, domain, infrastructure, and .NET solution.
- [`apps/catalog-worker/`](apps/catalog-worker/) — outbox dispatcher and RabbitMQ consumer.
- [`apps/catalog-web/`](apps/catalog-web/) — React SPA and Cypress specs.
- [`tests/`](tests/) — backend unit and integration tests.
- [`infrastructure/`](infrastructure/) — service configuration for Nginx, RabbitMQ, and Redis.
- [`scripts/`](scripts/) — local setup

## 5. Prerequisites

- **Run the stack:** Docker Engine, Docker Compose v2 (2.24.4 or later for Cypress), Bash, and OpenSSL.
- **Run the API example:** `curl` and `jq`.
- **Run tests locally:** the [.NET SDK pinned in `global.json`](global.json) for backend tests; [Node.js 24](apps/catalog-web/.nvmrc) and npm for frontend tests. Cypress also requires its OS browser libraries and, on Linux without a display, Xvfb.

## 6. Quick start using Docker Compose

From the repository root:

```bash
 bash scripts/init-env.sh
 docker compose up --build --wait
```

Open the [web application](http://localhost:8088) and sign in with the values in `.env`. The API applies migrations and seeds the development user on startup. The direct API listens at `http://localhost:5080`; check its [readiness endpoint](http://localhost:5080/health/ready). Run `docker compose down` to stop the stack without deleting data volumes.

## 7. Authentication and environment configuration

The setup script generates local secrets and preserves existing `.env` values. Use `SEED_USER_USERNAME` (default `admin`) and `SEED_USER_PASSWORD` to sign in. API clients call `POST /Auth/Login` and send `Authorization: Bearer <accessToken>` on protected requests. Keep `.env` and tokens private.

See [`.env.example`](.env.example) for credentials, ports, and cache settings. Set `OPENAPI_ENABLED=true` in `.env` before starting to enable [Scalar](http://localhost:5080/scalar/v1) and the [OpenAPI document](http://localhost:5080/openapi/v1.json). These URLs assume default ports.

## 8. Main API endpoints

Paths below are relative to the direct API; prefix them with `/api` on the web origin. All routes require a JWT except login, category pictures, health probes, and the opt-in API docs.

| Method and path | Purpose |
|---|---|
| `POST /Auth/Login` | Obtain a bearer token. |
| `POST /Category` | Create a category, optionally with a Base64 picture. |
| `GET /Categories`, `GET /Categories/{id}` | List categories or read one. |
| `GET /Categories/{id}/picture` | Retrieve a category picture. |
| `GET /Products` | Browse with `page`, `pageSize`, `search`, `categoryId`, `minPrice`, `maxPrice`, `discontinued`, `sortBy`, and `sortDirection`. |
| `POST /Products`, `GET /Products/{id}` | Create one product or read its details, including the category and picture URL when present. |
| `PUT /Products/{id}`, `DELETE /Products/{id}` | Update or delete a product. For updates, send all writable fields and the last read `ETag` as `If-Match`. |
| `POST /Product` | Generate products synchronously; returns `201` with insertion counts. |
| `POST /Products/bulk-jobs` | Queue generation; returns `202` with a job ID and `Location`. |
| `GET /Products/bulk-jobs`, `GET /Products/bulk-jobs/{jobId}` | List your jobs or check one job's status. |

## 9. Generating 100,000 products

Run once against a fresh stack, from the repository root, using the generated `.env`. The example creates the assessment categories via the API and uses their returned IDs rather than assuming pre-existing data.

```bash
(
  set -euo pipefail
  . ./.env
  api="${API_URL:-http://localhost:${API_PORT:-5080}}"
  json=(-H 'Content-Type: application/json')
  token=$(jq -n --arg u "$SEED_USER_USERNAME" --arg p "$SEED_USER_PASSWORD" \
    '{username:$u,password:$p}' | curl -fsS "${json[@]}" -d @- "$api/Auth/Login" | jq -er .accessToken)
  auth=(-H "Authorization: Bearer $token")
  category() {
    jq -n --arg name "$1" '{categoryName:$name}' | \
      curl -fsS "${auth[@]}" "${json[@]}" -d @- "$api/Category" | jq -er .categoryId
  }
  servers=$(category SERVIDORES)
  cloud=$(category CLOUD)
  jq -n --argjson a "$servers" --argjson b "$cloud" '{count:100000,categoryIds:[$a,$b],seed:2026}' | \
    curl -fsS "${auth[@]}" "${json[@]}" -d @- "$api/Product"
)
```

Expect `insertedCount: 100000`, split evenly between the two categories. To run in the background instead, send the same payload to `POST /Products/bulk-jobs` and poll the returned `Location` with your token until `Completed` or `Failed`. Reuse an optional `Idempotency-Key` header on submission retries to avoid creating another job. Both modes are also available from the web UI.

## 10. Running automated tests

Run from the repository root. Integration tests use Testcontainers with PostgreSQL, RabbitMQ, and Redis; Docker must be running, but the application stack is not required.

```bash
dotnet test --project tests/unit/Asisya.UnitTests
dotnet test --project tests/integration/Asisya.IntegrationTests
```

Cypress runs against a disposable Compose stack, not your development data. Run from the repository root with port `18088` and subnet `172.30.89.0/24` free.

```bash
(
  set -euo pipefail
  (cd apps/catalog-web && CYPRESS_INSTALL_BINARY=0 npm ci && npx cypress install)
  export FRONTEND_PORT=18088 CYPRESS_BASE_URL=http://127.0.0.1:18088
  export SEED_USER_USERNAME=catalog-e2e CATALOG_E2E_USERNAME=catalog-e2e
  for name in POSTGRES_PASSWORD JWT_SIGNING_KEY SEED_USER_PASSWORD RABBITMQ_PASSWORD REDIS_PASSWORD; do
    value=$(openssl rand -hex 32)
    export "$name=$value"
  done
  export CATALOG_E2E_PASSWORD="$SEED_USER_PASSWORD"
  export CATALOG_E2E_STACK_MARKER="$(openssl rand -hex 16)" E2E_STACK_MARKER_FILE="$(mktemp)"
  compose=(docker compose --env-file /dev/null -p "asisya-e2e-$CATALOG_E2E_STACK_MARKER"
    -f docker-compose.yml -f docker-compose.e2e.yml)
  trap '"${compose[@]}" down --volumes; rm -f -- "$E2E_STACK_MARKER_FILE"' EXIT
  printf '%s' "$CATALOG_E2E_STACK_MARKER" > "$E2E_STACK_MARKER_FILE"
  chmod 644 "$E2E_STACK_MARKER_FILE"
  "${compose[@]}" up --build --wait
  npm --prefix apps/catalog-web run e2e:run
)
```

## 11. CI/CD

The [GitHub Actions workflow](.github/workflows/ci.yml) is configured for pushes to `main`, pull requests, and manual runs. It checks formatting and migration drift, runs the backend tests and frontend type and lint checks, and builds the frontend and container images. It checks web and API readiness through Nginx, runs Cypress against the same disposable stack, and uploads test reports. It does not publish images or deploy to production.

## 12. Horizontal scalability strategy

**Implemented:** Compose runs on one host. Workers can run as competing consumers (`docker compose up -d --scale worker=2`), and Redis shares quotas across API replicas. PostgreSQL allows one bulk writer at a time, so more workers improve availability, not insertion throughput.
