# Inventory and order tracker

Public repo. Never commit secrets, tenant IDs or client IDs. See `README.md` for the architecture, routes and setup. The API uses .NET 8, EF Core, SQL Server and Blob Storage. The UI uses React, TypeScript, Vite and MSAL.

## Local work

- With Docker running, use `scripts/dev-services.sh up` for SQL and Azurite. Reset destroys local data. Use user secrets for connection strings. Run `dotnet build`, `dotnet test` and `dotnet run --project InventoryOrderTracker.Api --launch-profile http`. The API serves Swagger on port 5239.
- In `order-tracker-ui/`, install dependencies, run `npm run dev` on port 5173 and check `npm run lint && npm run build`.
- Use `dotnet tool restore` and `dotnet ef migrations add <Name> --project InventoryOrderTracker.Api`. Azure uses managed identity and Key Vault. Deployment runs migrations explicitly. No Azure startup migrations.

## Invariants

- Reserve stock with a conditional update that rejects insufficient quantity under concurrency. Low stock includes equality with the reorder threshold. Advance Pending → Processing → Shipped → Delivered one step at a time, logging each transition and timestamp.
- Validate every import row, apply valid rows together in one transaction and reconcile totals across inserted, updated, unchanged and rejected rows. Preserve the demand-report procedure.
- Guests may read products, orders and reports. Viewers may also read attachments, history and exports. Only Managers may mutate data. Keep the Manager fallback. Trust `X-Dev-Role` solely in Development with dev auth.

## Operations

Use `./deploy.sh status` to diagnose downtime. The Azure budget is $10 a month, and the API stops automatically at 50% of it ($5). Preserve that protection. Deployment targets are `api` for Azure and `ui` for S3 plus CloudFront. Use `start` only for an intended restart.
