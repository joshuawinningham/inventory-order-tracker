# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

B2B-style Inventory & Order Tracker — a full-stack app for managing products and tracking orders through fulfillment stages (Pending → Processing → Shipped → Delivered), with Microsoft Entra ID sign-in, role-based access, CSV import/export and order attachments.

## Tech Stack

- **Backend:** ASP.NET Core 8 Web API (C#), Entity Framework Core 8
- **Database:** SQL Server. Azure SQL Database (free offer, serverless) in Azure; the Azure SQL Database engine in a container locally and in tests
- **Files:** Azure Blob Storage (Azurite emulator locally)
- **Auth:** Microsoft Entra ID (JWT bearer). Roles `Manager` and `Viewer`; guests are read-only
- **Frontend:** React + TypeScript + Tailwind CSS, built with Vite; MSAL for sign-in
- **Hosting:** API on Azure Container Apps (image on ghcr.io, built by GitHub Actions); UI on AWS S3 + CloudFront
- **Solution file:** `InventoryOrderTracker.sln`

## Project Structure

```
inventory-order-tracker/
  InventoryOrderTracker.sln
  InventoryOrderTracker.Api/
    Auth/                            # Entra JWT validation, roles/policies, dev-only header auth
    Configuration/                   # Key Vault configuration loading
    Controllers/
    Data/                            # DbContext, seed data, DemoOrderSeeder, DatabaseSetup (--migrate)
    Imports/                         # CSV product import: validation, apply, reconciliation
    Middleware/                      # Error contract, 503 when the database is unavailable
    Migrations/
    Models/
    Storage/                         # IFileStore over Blob Storage
    Program.cs
  InventoryOrderTracker.Tests/       # xUnit integration tests (WebApplicationFactory + real SQL Server)
  order-tracker-ui/                  # React + TypeScript + Vite
    src/
      api/                           # fetch client, retry and "waking up" tracking
      auth/                          # MSAL sign-in, AuthProvider, dev role switcher
      components/
      pages/
  infra/                             # Bicep: everything in Azure
  scripts/dev-services.sh            # local SQL Server + Azurite containers
  deploy.sh                          # api -> Azure, ui -> S3 + CloudFront
  .github/workflows/ci.yml           # tests, UI build, image publish
```

## Common Commands

### Local services (needs Docker; Colima works)
```bash
scripts/dev-services.sh up            # SQL Server on 1433 + Azurite on 10000; stores the connection string in user secrets
scripts/dev-services.sh reset         # throw the local data away
```

### Backend
```bash
dotnet build
dotnet run --project InventoryOrderTracker.Api --launch-profile http   # http://localhost:5239, Swagger at /swagger
dotnet test                                                            # uses the dev container if running, else Testcontainers
dotnet ef migrations add <Name> --project InventoryOrderTracker.Api    # dotnet-ef is a local tool: run `dotnet tool restore` once
```

### Frontend (from order-tracker-ui/)
```bash
npm install
npm run dev                           # http://localhost:5173
npm run lint && npm run build
```

### Deploy
```bash
./deploy.sh api                       # Entra app registration, Azure resources (Bicep), migrations
./deploy.sh ui                        # build against the Azure API, publish to S3 + CloudFront
./deploy.sh start                     # start the API again after the budget's automatic stop
```

The subscription budget stops the Container App when the month's spend reaches $5 (budget → action group → Logic App with a one-action custom role). `./deploy.sh status` shows when it is stopped.

## Data Model

Entities: **Product**, **Order**, **OrderItem**, **StatusHistory**, **ImportBatch**, **OrderAttachment**.

- `Order` has many `OrderItem`s (each referencing a `Product`), many `StatusHistory` entries and many `OrderAttachment`s
- `OrderStatus` enum: `Pending`, `Processing`, `Shipped`, `Delivered`
- `dbo.usp_ProductDemandReport` (stored procedure, created in a migration) backs the demand report

## Business Logic Rules

- **Creating an order** deducts `QuantityOnHand` for each product with a conditional `UPDATE ... WHERE QuantityOnHand >= @qty`, so concurrent orders can never oversell. Reject if insufficient stock.
- **Status transitions** must follow strict order: Pending → Processing → Shipped → Delivered. No skipping steps.
- **Every status change** logs to `StatusHistory` with timestamp.
- **Low stock** = products where `QuantityOnHand <= ReorderThreshold`.
- **Product import** validates every row, applies the good rows in one transaction, and reports the rejected ones; totals must reconcile (rows = inserted + updated + unchanged + rejected).

## Authorization

- Guests (no token): read products, orders and reports.
- `Viewer`: also attachments, import history and exports.
- `Manager`: also create orders, advance status, edit products, import files, upload/delete attachments.
- The fallback policy is Manager-only: an endpoint without an attribute is locked, not public.
- `Auth:Mode=Dev` (Development only) trusts an `X-Dev-Role` header instead of a token.

## Configuration

- Local: `appsettings.Development.json` + user secrets (connection string written by `dev-services.sh`).
- Azure: `KeyVault:Uri` env var → settings loaded from Key Vault with the app's managed identity. No passwords or keys exist; never add any.
- Migrations do not run at startup in Azure (`Database:MigrateOnStartup` is only true in Development). `deploy.sh` runs `--migrate` as the database admin.
- This repo is public: no secrets, tenant IDs or client IDs in code or history.

## API Endpoints

- `GET/POST /api/products`, `GET/PUT /api/products/{id}`, `GET /api/products/low-stock`
- `GET/POST /api/orders`, `GET /api/orders/{id}`, `PUT /api/orders/{id}/status`, `GET /api/orders/{id}/history`
- `GET/POST /api/orders/{id}/attachments`, `GET/DELETE /api/orders/{id}/attachments/{attachmentId}`
- `POST /api/imports/products`, `GET /api/imports`, `GET /api/imports/{id}/original|rejected`, `GET /api/imports/template`
- `POST /api/exports/orders`, `GET /api/exports`, `GET /api/exports/{yyyy}/{MM}/{file}`
- `GET /api/reports/product-demand?days=30`, `GET /api/me`, `GET /health`

## Frontend Pages

- **Dashboard** (`/`): summary cards, recent orders, low-stock alerts, product demand report
- **Products** (`/products`): table; add and inline edit for Managers
- **Orders** (`/orders`): filterable table by status
- **Order Detail** (`/orders/:id`): items, attachments, status timeline, "Advance Status" for Managers
- **New Order** (`/orders/new`): Managers only
- **Import / Export** (`/data`): CSV import with per-row results, import history, order export
