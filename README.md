# Inventory & Order Tracker

A full-stack B2B inventory and order fulfillment app. Track products and stock levels, place orders that reserve inventory, move orders through fulfillment with a complete audit trail, load stock counts from CSV files and export orders back out.

The React UI is hosted on AWS (S3 + CloudFront). The API runs on Azure: Container Apps, Azure SQL Database, Blob Storage, Key Vault and Microsoft Entra ID. It was migrated there from AWS App Runner.

**Live demo:** [d1t1jyx1chuvoh.cloudfront.net](https://d1t1jyx1chuvoh.cloudfront.net) · **API docs (Swagger):** [order-tracker-api.wittypond-78fd20f9.centralus.azurecontainerapps.io/swagger](https://order-tracker-api.wittypond-78fd20f9.centralus.azurecontainerapps.io/swagger)

> Anyone can browse the demo as a read-only guest. Creating orders, editing stock, importing files and attachments need a Microsoft sign-in with a role, described under [Sign-in and roles](#sign-in-and-roles).
>
> The API and its database switch off when idle to stay inside Azure's free allowances, so the first visit after a quiet spell takes about a minute and a half to load. The UI says so while it waits.

![Dashboard](docs/dashboard.png)

![Order detail with an attachment and the status timeline](docs/order-detail.png)

## Features

- **Product management**: create and edit products with unique SKUs and stock levels
- **Order fulfillment workflow**: orders move Pending → Processing → Shipped → Delivered, one step at a time, enforced by the API
- **Inventory control**: placing an order deducts stock in a single transaction; if any line is short, the whole order is rejected and nothing is deducted. Concurrent orders cannot oversell
- **CSV import of products and stock levels**: the uploaded file is stored, every row is validated, good rows are applied together and rejected rows come back with a reason each, on screen and as a downloadable file
- **CSV export of orders**: filter by status and date, download the file, and find earlier exports again
- **Order attachments**: packing slips and proofs of delivery (PDF, PNG, JPEG) stored against an order
- **Sign in with Microsoft**: two roles, Manager and Viewer, plus a read-only guest view
- **Demand report**: units ordered, units awaiting shipment and days of stock cover per product, computed by a stored procedure
- **Low-stock alerts** and an **audit trail** of every status change
- **Responsive UI**: works on desktop and mobile

## Tech Stack

| Layer | Technology |
|-------|-----------|
| Backend API | ASP.NET Core 8 (C#), REST controllers, Swagger / OpenAPI |
| Data access | Entity Framework Core 8 with migrations, plus T-SQL where it earns its place |
| Database | Azure SQL Database (serverless, free offer) |
| File storage | Azure Blob Storage |
| Identity | Microsoft Entra ID: MSAL in the browser, JWT validation and role policies in the API |
| Configuration | Azure Key Vault, read with a managed identity |
| Frontend | React 19, TypeScript, Tailwind CSS, React Router, Vite |
| Testing | xUnit integration tests with `WebApplicationFactory` against a real SQL Server engine |
| Hosting | Azure Container Apps (API), AWS S3 + CloudFront (UI) |
| CI/CD | GitHub Actions: tests, UI build, container image to GitHub's registry; Bicep for the Azure resources |

## Architecture

```
            Browser
               │
               ├── static files ──▶  AWS CloudFront ──▶ S3            (React app)
               │
               ├── sign-in ───────▶  Microsoft Entra ID               (authorization code + PKCE)
               │
               └── HTTPS + bearer token
                        │
                        ▼
        ┌─────────────────────────────────┐        ┌──────────────────────────┐
        │ Azure Container Apps            │        │ GitHub Actions           │
        │ ASP.NET Core 8 API              │◀─ image ─ ghcr.io ◀── build + test │
        │ scales 0 → 1 replica            │        └──────────────────────────┘
        └───────────────┬─────────────────┘
                        │ one user-assigned managed identity, no passwords or keys
        ┌───────────────┼──────────────────────┐
        ▼               ▼                      ▼
   Azure SQL       Blob Storage            Key Vault
   Database        imports / exports /     settings loaded
   (serverless,    attachments             at startup
   auto-pause)
```

**Data model:** `Product`, `Order`, `OrderItem`, `StatusHistory`, `ImportBatch` and `OrderAttachment`. An order has many items (each referencing a product), many history entries and many attachments.

## Sign-in and roles

| | Guest (no sign-in) | Viewer | Manager |
|---|:---:|:---:|:---:|
| Browse products, orders, dashboard, demand report | ✓ | ✓ | ✓ |
| See and download attachments, import history, exports | | ✓ | ✓ |
| Export orders | | ✓ | ✓ |
| Create orders, advance status, add and edit products | | | ✓ |
| Import a product file, upload and delete attachments | | | ✓ |

- The app registration is **single tenant** and requires a role assignment to sign in, so a Microsoft account from outside the directory, or one inside it without a role, is turned away by Entra ID before it reaches the app. That is why the public demo is read-only for visitors.
- The browser signs in with the authorization code flow and PKCE. There is no client secret.
- The API validates the token's signature, issuer, audience, lifetime and scope, then applies role policies. The UI hides what a visitor cannot do, but the API is what enforces it: the same request from a guest gets `401`, from a Viewer `403`.
- An endpoint with no explicit rule is Manager-only, so forgetting an attribute locks an endpoint instead of opening it.

## No stored credentials

The API runs as one user-assigned managed identity. Each service grants that identity access by name:

- **Azure SQL Database** accepts Entra ID sign-ins only. The server has no SQL logins and no admin password. The identity is a database user with `db_datareader`, `db_datawriter` and `EXECUTE` on one procedure. It cannot change the schema; migrations are applied at deploy time by the signed-in admin.
- **Blob Storage** has shared keys and anonymous access switched off. The identity holds the Storage Blob Data Contributor role.
- **Key Vault** uses role-based access. The identity can read secrets and nothing else.

With managed identity and a public sign-in client there is no password, key or client secret anywhere in the system. Key Vault therefore holds settings rather than passwords: the tenant ID, the app registration's client ID, the database connection string (which names the identity instead of carrying a password) and the storage address. Loading them from the vault at startup keeps tenant-specific values out of this public repository and out of the container image.

## What it costs

The target is $0 a month, and nothing has a fixed monthly fee.

| Resource | Why it is free or close to it |
|---|---|
| Container Apps | Scales to zero when idle. The monthly free grant covers 180,000 vCPU-seconds and 360,000 GiB-seconds. Capped at one 0.25 vCPU replica |
| Azure SQL Database | Free offer: 100,000 vCore-seconds and 32 GB a month. Set to pause, not bill, if the allowance runs out |
| Blob Storage | Pay per use; a few megabytes of CSV files costs a fraction of a cent |
| Key Vault | Pay per operation ($0.03 per 10,000); read once per cold start |
| Log Analytics | First 5 GB a month free; a daily cap keeps it inside that |
| S3 + CloudFront | Unchanged from before |

Guard rails: one replica at most, so the worst case for the API is one small container running all month (about $14); the database cannot bill at all; and a subscription budget emails at 10%, 50% and 100% of $10.

Azure has no hard spending cap on a pay-as-you-go subscription, so the budget also acts as one. When the month's spend reaches $5, the budget calls an action group, which runs a Logic App whose single step stops the Container App, the only resource here that can bill more than pennies. The Logic App signs in with its own managed identity, and that identity holds a custom role allowing one action on one resource: stop this app. It is not instant. Azure evaluates budgets about once a day on cost data that is 8 to 24 hours old, so spend can run roughly a day (about 50 cents at the worst-case rate) past the threshold. `./deploy.sh start` brings the API back.

The trade-off is the cold start, and that the free database allowance is finite: at the minimum compute size it is roughly 55 hours of being awake per month. If a month's traffic used all of it, the demo's data would be unavailable until the next month while everything else stayed up. `./deploy.sh status` shows what is left.

## Design Notes

- **Stock deduction that cannot oversell.** Order creation used to read each product's stock, check it, and write the new value. Two orders arriving together could both read the same stock and both succeed: a test that fires 30 concurrent orders at a product with enough stock for 10 saw all 30 accepted. Deduction is now a single conditional statement per line, `UPDATE Products SET QuantityOnHand = QuantityOnHand - @qty WHERE Id = @id AND QuantityOnHand >= @qty`, inside the order's transaction. The database decides, one row lock at a time, and exactly 10 succeed. Lines are processed in product order so two orders cannot deadlock on each other.
- **An index measured, not assumed.** Listing orders by status is the app's most common query. With 200,000 orders, 4,000 of them Pending, adding an index on `(Status, CreatedAt DESC)` that includes the listed columns took the Orders table from a clustered index scan to an index seek, from 2,298 logical reads to 40, and from about 110 ms to about 37 ms.
- **A stored procedure where SQL is the better tool.** The demand report aggregates order lines per product with a CTE, a conditional sum for units not yet shipped, `DENSE_RANK()` for the ranking and a guarded division for days of cover. It lives in a migration next to the schema it reads and is called through EF Core.
- **Imports are validated, applied and reconciled.** Every row is checked before anything is written. Good rows are applied in one transaction, so an import is all of its good rows or none of them. The result reconciles (rows read = added + updated + unchanged + rejected) and reports the net change in stock, and each applied row shows its quantity before and after. The original file and a rejected-rows file are kept in Blob Storage under the import's ID.
- **Uploads are treated as hostile.** File type is decided from the file's first bytes, not its name or the browser's claim. Blobs are stored under generated names, sizes and counts are limited, downloads are sent with `nosniff`, and exported cells that a spreadsheet would run as a formula are neutralised.
- **Built to pause.** The serverless database refuses the first connection while it resumes. EF Core's retrying execution strategy rides that out inside the request, anything that still fails comes back as `503` with `Retry-After` instead of `500`, the health probe never touches the database, and the UI retries reads and explains the wait.
- **Server-enforced state machine.** Clients can only *advance* an order, never set an arbitrary status, so steps can't be skipped.
- **Consistent error contract.** Failures return `{ message, code }` with stable codes (`INSUFFICIENT_STOCK`, `DUPLICATE_SKU`, `FORBIDDEN`, `INVALID_HEADER`, …) and the right status code, which the UI surfaces directly.
- **From SQLite back to SQL Server.** The first version ran SQL Server on Amazon RDS, then moved to embedded SQLite to avoid paying for an idle database. Azure SQL's free serverless offer removes that cost, so the app is back on SQL Server with real concurrency control, and the tests run against the same engine instead of an in-memory stand-in.
- **UTC everywhere.** Timestamps are stored and returned as UTC (`...Z`) and converted to the viewer's local time in the browser.

## API

Interactive docs are at [`/swagger`](https://order-tracker-api.wittypond-78fd20f9.centralus.azurecontainerapps.io/swagger). 🔓 marks endpoints open to guests.

| Method | Endpoint | Needs | Description |
|--------|----------|-------|-------------|
| GET | `/api/products`, `/api/products/{id}`, `/api/products/low-stock` | 🔓 | Products and low-stock list |
| POST, PUT | `/api/products`, `/api/products/{id}` | Manager | Create or update a product |
| GET | `/api/orders?status=`, `/api/orders/{id}`, `/api/orders/{id}/history` | 🔓 | Orders, items and audit trail |
| POST | `/api/orders` | Manager | Create an order (deducts stock) |
| PUT | `/api/orders/{id}/status` | Manager | Advance to the next status |
| GET | `/api/orders/{id}/attachments`, `…/attachments/{attachmentId}` | Viewer | List or download attachments |
| POST, DELETE | `/api/orders/{id}/attachments`, `…/attachments/{attachmentId}` | Manager | Upload or delete an attachment |
| POST | `/api/imports/products` | Manager | Import a product CSV |
| GET | `/api/imports`, `/api/imports/{id}/original`, `/api/imports/{id}/rejected` | Viewer | Import history and stored files |
| GET | `/api/imports/template` | 🔓 | A sample CSV |
| POST | `/api/exports/orders?status=&from=&to=` | Viewer | Export orders to CSV |
| GET | `/api/exports`, `/api/exports/{yyyy}/{MM}/{file}` | Viewer | Recent exports |
| GET | `/api/reports/product-demand?days=30` | 🔓 | Demand report |
| GET | `/api/me` | 🔓 | Who the API thinks you are and what you may do |

## Running Locally

Local development needs no Azure account. SQL Server and Blob Storage run as containers, and a role switcher in the sidebar stands in for Microsoft sign-in.

**Prerequisites:** [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), [Node.js](https://nodejs.org/) 20+, and Docker (on a Mac, [Colima](https://github.com/abiosoft/colima) works: `brew install colima docker && colima start --memory 4`).

```bash
# SQL Server on localhost:1433 and the Blob Storage emulator on localhost:10000
scripts/dev-services.sh up
```

```bash
# API: http://localhost:5239 (Swagger at /swagger). Applies migrations and seeds demo data.
dotnet run --project InventoryOrderTracker.Api --launch-profile http
```

```bash
# UI: http://localhost:5173
cd order-tracker-ui && npm install && npm run dev
```

The SQL container is Microsoft's Azure SQL Database engine image, which runs natively on Apple Silicon. `dev-services.sh` generates a local password for it into a git-ignored file and stores the connection string in .NET user secrets, so nothing local is committed either.

What local does not reproduce: Entra ID sign-in (a development-only header names the role instead, and the API refuses to start in that mode outside Development), managed identity, Key Vault, and the database pausing.

## Tests

```bash
dotnet test
```

The tests boot the real API in memory with `WebApplicationFactory` and run it against a real SQL Server engine: the local container if it is running, otherwise one started for the run with Testcontainers. Each test class gets its own database. Blob Storage is replaced with an in-memory store, except for a few tests that run the Blob code against the Azurite emulator. Nothing needs an Azure connection.

Token validation is real: the tests sign tokens with their own key and the API validates them the same way it validates Entra's. Coverage includes role checks on every protected endpoint (guest, Viewer, Manager, wrong audience, wrong issuer, expired, missing scope), CSV validation row by row, import apply and reconciliation, export contents and filters, attachment type and size rules, the concurrent-order stock test, the status state machine, the `--migrate` command, rate limiting, and behaviour when the database is unreachable.

## Deployment

```bash
./deploy.sh api      # Azure: app registration, resources, database migrations
./deploy.sh ui       # AWS: build against the Azure API, publish to S3 + CloudFront
./deploy.sh status   # URLs, month-to-date Azure cost, free database time left
./deploy.sh start    # start the API again after the budget stopped it
```

1. **Push to `main`.** GitHub Actions runs the tests, builds the UI, and publishes the API image to `ghcr.io` tagged with the commit. The package has to be made public once, after its first publish, so Azure can pull it without credentials.
2. **`az login`, then `./deploy.sh api`.** It creates or updates the Entra ID app registration (roles, sign-in redirect addresses), deploys [`infra/main.bicep`](infra/main.bicep), then applies EF Core migrations as the signed-in admin and grants the API's managed identity its read and write access. The database server only accepts Azure-hosted callers, so the script opens it to the deploying machine for the length of the migration and closes it again.
3. **`./deploy.sh ui`.** It builds the UI with the API address and sign-in identifiers, syncs it to S3 and invalidates the CloudFront cache.
4. **`./deploy.sh grant someone@yourtenant.onmicrosoft.com Viewer`** gives a directory user a role.

Everything is created in Central US. Azure closes some regions to new SQL servers on new subscriptions, so the script checks first and says so; choose another with `AZURE_LOCATION=westus3 ./deploy.sh api`.

GitHub holds no Azure credentials: the pipeline builds and publishes, and the deploy runs from a signed-in terminal. Tenant and client IDs are read from the signed-in Azure account at deploy time and are never committed.
