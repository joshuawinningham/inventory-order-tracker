#!/bin/bash
set -euo pipefail

# ============================================================
# Order Tracker deployment
#
#   UI  -> AWS S3 + CloudFront
#   API -> Azure Container Apps (image built by GitHub Actions, pulled from ghcr.io)
#
# Usage:
#   ./deploy.sh api                    Create or update everything in Azure, then apply
#                                      database migrations. Safe to run again.
#   ./deploy.sh ui                     Build the React app against the Azure API and
#                                      publish it to S3 + CloudFront.
#   ./deploy.sh all                    api, then ui.
#   ./deploy.sh grant USER ROLE        Give a directory user the Manager or Viewer role.
#   ./deploy.sh status                 URLs, this month's Azure cost, free database time left.
#   ./deploy.sh start                  Start the API again after the budget stopped it.
#
# Prerequisites:
#   - az login        (Azure; the signed-in user becomes the database admin)
#   - aws configure   (AWS; only needed for "ui")
#   - .NET 8 SDK, Node.js, and the commit you are deploying pushed to GitHub so that
#     Actions has built its image
#
# Nothing tenant-specific is stored in this repository. Tenant and client IDs are read
# from the signed-in Azure account at deploy time; the UI build receives them through a
# git-ignored .env.production.
# ============================================================

cd "$(dirname "$0")"

# ---- Azure ----
RESOURCE_GROUP="${AZURE_RESOURCE_GROUP:-order-tracker}"
LOCATION="${AZURE_LOCATION:-centralus}"
SQL_LOCATION="${AZURE_SQL_LOCATION:-$LOCATION}"
DEPLOYMENT_NAME="order-tracker"
ENTRA_APP_NAME="Inventory Order Tracker"
IMAGE_REPO="joshuawinningham/inventory-order-tracker-api"
BUDGET_AMOUNT="${BUDGET_AMOUNT:-10}"
# The API is stopped automatically when the month's Azure spend reaches this share of the
# budget: 50% of $10 is $5. See "Automatic stop" in infra/resources.bicep.
STOP_API_AT_PERCENT="${STOP_API_AT_PERCENT:-50}"
CONTAINER_APP="order-tracker-api"

# Fixed IDs for the two app roles and the API permission. They only need to be unique
# inside the app registration, so they are the same in every tenant and are not secrets.
ROLE_MANAGER_ID="c955b12a-e3a8-44c6-b550-36ce0b7f2895"
ROLE_VIEWER_ID="132eb6f4-55a8-4c93-bff5-7d1ff1f4bd0a"
SCOPE_ID="96830090-e6d2-47f5-932f-1e299a0b50bc"

# ---- AWS (UI hosting; created once, never removed by this script) ----
AWS_ACCOUNT_ID=482817994966
AWS_REGION=us-east-1
S3_BUCKET=order-tracker-ui-$AWS_ACCOUNT_ID
UI_ORIGIN="${UI_ORIGIN:-https://d1t1jyx1chuvoh.cloudfront.net}"

say()  { printf '\n=== %s ===\n' "$*"; }
fail() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }

# az prints Python warnings on stderr with some Python versions; keep output readable.
az() { command az "$@" 2> >(grep -v -E 'SyntaxWarning|excludedActions' >&2); }

require_azure() {
  command -v az >/dev/null || fail "The Azure CLI is not installed (brew install azure-cli)."
  az account show >/dev/null 2>&1 || fail "Not signed in to Azure. Run: az login"
  echo "Azure subscription: $(az account show --query name -o tsv)"
}

# PATCHes a Microsoft Graph object with the JSON on stdin.
graph_patch() {
  local body
  body=$(mktemp)
  cat > "$body"
  local status=0
  az rest --method PATCH --uri "https://graph.microsoft.com/v1.0/$1" \
    --headers "Content-Type=application/json" --body "@$body" >/dev/null || status=$?
  rm -f "$body"
  return $status
}

# ------------------------------------------------------------
# Entra ID app registration: one registration is both the sign-in client for the React
# app and the API that tokens are issued for. Idempotent.
# ------------------------------------------------------------
entra_setup() {
  say "Entra ID app registration"

  APP_CLIENT_ID=$(az ad app list --display-name "$ENTRA_APP_NAME" --query "[0].appId" -o tsv)
  if [ -z "$APP_CLIENT_ID" ]; then
    # AzureADMyOrg = single tenant: only accounts in this directory can sign in.
    APP_CLIENT_ID=$(az ad app create --display-name "$ENTRA_APP_NAME" \
      --sign-in-audience AzureADMyOrg --query appId -o tsv)
    echo "Created app registration."
  fi
  local app_object_id
  app_object_id=$(az ad app show --id "$APP_CLIENT_ID" --query id -o tsv)

  local api_block
  api_block=$(cat <<JSON
"requestedAccessTokenVersion": 2,
    "oauth2PermissionScopes": [{
      "id": "$SCOPE_ID",
      "value": "access_as_user",
      "type": "User",
      "isEnabled": true,
      "adminConsentDisplayName": "Use the Order Tracker API",
      "adminConsentDescription": "Lets the Order Tracker web app call its API as the signed-in user.",
      "userConsentDisplayName": "Use the Order Tracker API",
      "userConsentDescription": "Lets the Order Tracker web app call its API as you."
    }]
JSON
)

  # No client secret and no implicit flow: the browser uses authorization code + PKCE.
  graph_patch "applications/$app_object_id" <<JSON
{
  "identifierUris": ["api://$APP_CLIENT_ID"],
  "api": { $api_block },
  "appRoles": [
    {
      "id": "$ROLE_MANAGER_ID", "value": "Manager", "displayName": "Manager", "isEnabled": true,
      "allowedMemberTypes": ["User"],
      "description": "Create orders, change order status, edit products and stock, import files."
    },
    {
      "id": "$ROLE_VIEWER_ID", "value": "Viewer", "displayName": "Viewer", "isEnabled": true,
      "allowedMemberTypes": ["User"],
      "description": "Read everything, including attachments, import history and exports."
    }
  ],
  "spa": { "redirectUris": ["$UI_ORIGIN", "http://localhost:5173"] },
  "web": { "implicitGrantSettings": { "enableIdTokenIssuance": false, "enableAccessTokenIssuance": false } }
}
JSON

  # The web app is pre-authorized for its own API, so users are not shown a consent screen.
  graph_patch "applications/$app_object_id" <<JSON || echo "Note: could not pre-authorize the web app; users may see a one-time consent screen."
{
  "api": {
    $api_block,
    "preAuthorizedApplications": [{ "appId": "$APP_CLIENT_ID", "delegatedPermissionIds": ["$SCOPE_ID"] }]
  }
}
JSON

  SP_OBJECT_ID=$(az ad sp list --filter "appId eq '$APP_CLIENT_ID'" --query "[0].id" -o tsv)
  if [ -z "$SP_OBJECT_ID" ]; then
    SP_OBJECT_ID=$(az ad sp create --id "$APP_CLIENT_ID" --query id -o tsv)
  fi
  # Only users who have been given a role can sign in at all.
  az ad sp update --id "$SP_OBJECT_ID" --set appRoleAssignmentRequired=true >/dev/null

  echo "App registration ready. Sign-in is limited to users with the Manager or Viewer role."
}

grant_role() {
  local user="$1" role="$2" role_id user_id
  case "$role" in
    Manager) role_id="$ROLE_MANAGER_ID" ;;
    Viewer)  role_id="$ROLE_VIEWER_ID" ;;
    *) fail "Role must be Manager or Viewer." ;;
  esac
  : "${SP_OBJECT_ID:=$(az ad sp list --display-name "$ENTRA_APP_NAME" --query "[0].id" -o tsv)}"
  [ -n "$SP_OBJECT_ID" ] || fail "The app registration does not exist yet. Run: ./deploy.sh api"

  if [ "$user" = "me" ]; then
    user_id=$(az ad signed-in-user show --query id -o tsv)
  else
    user_id=$(az ad user show --id "$user" --query id -o tsv) || fail "No directory user '$user'."
  fi

  local existing
  existing=$(az rest --method GET \
    --uri "https://graph.microsoft.com/v1.0/servicePrincipals/$SP_OBJECT_ID/appRoleAssignedTo" \
    --query "value[?principalId=='$user_id' && appRoleId=='$role_id'] | length(@)" -o tsv)
  if [ "$existing" != "0" ]; then
    echo "$user already has the $role role."
    return
  fi

  az rest --method POST \
    --uri "https://graph.microsoft.com/v1.0/servicePrincipals/$SP_OBJECT_ID/appRoleAssignedTo" \
    --headers "Content-Type=application/json" \
    --body "{\"principalId\":\"$user_id\",\"resourceId\":\"$SP_OBJECT_ID\",\"appRoleId\":\"$role_id\"}" >/dev/null
  echo "$user now has the $role role. It takes effect the next time they sign in."
}

# ------------------------------------------------------------
# The image GitHub Actions built for the commit being deployed.
# ------------------------------------------------------------
image_is_pullable() {
  local tag="$1" token
  token=$(curl -fsS "https://ghcr.io/token?scope=repository:${IMAGE_REPO}:pull" \
    | python3 -c 'import sys, json; print(json.load(sys.stdin)["token"])') || return 1
  curl -fsS -o /dev/null \
    -H "Authorization: Bearer $token" \
    -H "Accept: application/vnd.oci.image.index.v1+json, application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.v2+json, application/vnd.docker.distribution.manifest.list.v2+json" \
    "https://ghcr.io/v2/${IMAGE_REPO}/manifests/${tag}"
}

resolve_image() {
  local tag="${IMAGE_TAG:-$(git rev-parse HEAD)}"
  API_IMAGE="ghcr.io/${IMAGE_REPO}:${tag}"
  if ! image_is_pullable "$tag"; then
    fail "Cannot pull $API_IMAGE without signing in.
  - Has this commit been pushed, and has the CI workflow finished?  gh run list --limit 3
  - Is the package public? A new package starts private:
    https://github.com/users/joshuawinningham/packages/container/inventory-order-tracker-api/settings"
  fi
  echo "Image: $API_IMAGE"
}

# ------------------------------------------------------------
# Azure resources (infra/main.bicep). Creating and updating are the same operation.
# ------------------------------------------------------------
provision() {
  say "Azure resources"

  # A new subscription has not used these services before.
  local ns
  for ns in Microsoft.App Microsoft.OperationalInsights Microsoft.Sql Microsoft.KeyVault \
            Microsoft.Storage Microsoft.ManagedIdentity Microsoft.Consumption Microsoft.Insights \
            Microsoft.Logic; do
    if [ "$(az provider show --namespace "$ns" --query registrationState -o tsv)" != "Registered" ]; then
      echo "Registering $ns..."
      az provider register --namespace "$ns" --wait
    fi
  done

  # Azure closes busy regions to new SQL servers, per subscription. Asking first turns a
  # failure ten minutes into the deployment into a message before anything is created.
  local sub sql_status
  sub=$(az account show --query id -o tsv)
  sql_status=$(az rest --method get \
    --url "https://management.azure.com/subscriptions/$sub/providers/Microsoft.Sql/locations/$SQL_LOCATION/capabilities?api-version=2023-08-01" \
    --query status -o tsv)
  [ "$sql_status" = "Available" ] || [ "$sql_status" = "Default" ] \
    || fail "Azure is not accepting new SQL servers in '$SQL_LOCATION' for this subscription. Pick another region: AZURE_LOCATION=westus3 ./deploy.sh api"

  local admin_id admin_login budget_email
  admin_id=$(az ad signed-in-user show --query id -o tsv)
  admin_login=$(az ad signed-in-user show --query userPrincipalName -o tsv)
  # Spending alerts go to the address you sign in to Azure with unless BUDGET_EMAIL is set.
  budget_email="${BUDGET_EMAIL:-$(az account show --query user.name -o tsv)}"

  az deployment sub create \
    --name "$DEPLOYMENT_NAME" \
    --location "$LOCATION" \
    --template-file infra/main.bicep \
    --parameters \
      location="$LOCATION" \
      sqlLocation="$SQL_LOCATION" \
      resourceGroupName="$RESOURCE_GROUP" \
      apiImage="$API_IMAGE" \
      entraClientId="$APP_CLIENT_ID" \
      sqlAdminLogin="$admin_login" \
      sqlAdminObjectId="$admin_id" \
      allowedOrigin="$UI_ORIGIN" \
      budgetEmail="$budget_email" \
      budgetAmount="$BUDGET_AMOUNT" \
      stopApiAtPercent="$STOP_API_AT_PERCENT" \
    --query "properties.provisioningState" -o tsv

  read_outputs
}

read_outputs() {
  local out
  out=$(az deployment sub show --name "$DEPLOYMENT_NAME" --query properties.outputs -o json 2>/dev/null) \
    || fail "Azure has not been set up yet. Run: ./deploy.sh api"
  output() { echo "$out" | python3 -c "import sys, json; print(json.load(sys.stdin)['$1']['value'])"; }
  API_URL=$(output apiUrl)
  SQL_SERVER=$(output sqlServerName)
  SQL_FQDN=$(output sqlServerFqdn)
  DATABASE=$(output databaseName)
  IDENTITY_NAME=$(output identityName)
  IDENTITY_CLIENT_ID=$(output identityClientId)
}

# ------------------------------------------------------------
# Database schema and demo data, applied as the signed-in admin. The running app's
# identity is only ever given read/write on rows (see DatabaseSetup.cs).
# ------------------------------------------------------------
migrate() {
  say "Database migrations"

  # The server only accepts Azure-hosted callers. Open it to this machine for the
  # duration of the migration, then close it again, even if the migration fails.
  local my_ip rule="deploy-$(date +%s)"
  my_ip=$(curl -fsS https://api.ipify.org)
  az sql server firewall-rule create -g "$RESOURCE_GROUP" -s "$SQL_SERVER" -n "$rule" \
    --start-ip-address "$my_ip" --end-ip-address "$my_ip" >/dev/null
  trap 'az sql server firewall-rule delete -g "$RESOURCE_GROUP" -s "$SQL_SERVER" -n "'"$rule"'" >/dev/null || true' EXIT

  # "Active Directory Default" signs in with your az login. No password is involved.
  # AZURE_TOKEN_CREDENTIALS limits the sign-in to the Azure CLI. Left to try every
  # credential type in turn, the client takes so long that the server drops the login.
  # A new firewall rule can also take a minute or two to apply, so the command is
  # repeated until it gets through. It is safe to repeat.
  local attempt
  for attempt in 1 2 3 4 5 6; do
    if ASPNETCORE_ENVIRONMENT=Production AZURE_TOKEN_CREDENTIALS=AzureCliCredential \
       ConnectionStrings__DefaultConnection="Server=tcp:$SQL_FQDN,1433;Database=$DATABASE;Authentication=Active Directory Default;Encrypt=True;TrustServerCertificate=False;Connect Timeout=90" \
         dotnet run --project InventoryOrderTracker.Api --no-launch-profile -- \
           --migrate --grant-app "$IDENTITY_NAME" --app-client-id "$IDENTITY_CLIENT_ID"; then
      break
    fi
    [ "$attempt" -lt 6 ] || fail "Migrations did not run. The error is above."
    echo "Could not reach the database yet (attempt $attempt of 6). Trying again in 30 seconds..."
    sleep 30
  done

  az sql server firewall-rule delete -g "$RESOURCE_GROUP" -s "$SQL_SERVER" -n "$rule" >/dev/null
  trap - EXIT
}

# "Running" or "Stopped". Stopped means the budget's automatic stop fired (or someone
# stopped the app by hand). A stopped app runs nothing and costs nothing.
api_state() {
  az containerapp show -g "$RESOURCE_GROUP" -n "$CONTAINER_APP" --query properties.runningStatus -o tsv
}

wait_for_health() {
  echo "Waiting for $API_URL/health ..."
  local i
  for i in $(seq 1 30); do
    if curl -fsS -m 30 "$API_URL/health" >/dev/null 2>&1; then
      echo "API is healthy: $API_URL"
      return
    fi
    sleep 5
  done
  fail "The API did not become healthy. Check: az containerapp logs show -g $RESOURCE_GROUP -n $CONTAINER_APP"
}

start_api() {
  require_azure
  read_outputs
  say "API"
  if [ "$(api_state)" != "Stopped" ]; then
    echo "The API is not stopped. Nothing to do."
    return
  fi
  local sub
  sub=$(az account show --query id -o tsv)
  az rest --method post \
    --url "https://management.azure.com/subscriptions/$sub/resourceGroups/$RESOURCE_GROUP/providers/Microsoft.App/containerApps/$CONTAINER_APP/start?api-version=2024-03-01" >/dev/null
  echo "Start requested."
  wait_for_health
  echo "If the budget stopped it, check what was spent before leaving it running: ./deploy.sh status"
}

deploy_api() {
  require_azure
  resolve_image
  entra_setup
  grant_role me Manager
  provision
  migrate

  say "API"
  if [ "$(api_state)" = "Stopped" ]; then
    echo "Deployed, but the API is stopped (by the budget's automatic stop, or by hand)."
    echo "Start it with: ./deploy.sh start"
    return
  fi
  wait_for_health
}

# ------------------------------------------------------------
# UI: build against the Azure API, publish to S3, refresh CloudFront.
# ------------------------------------------------------------
deploy_ui() {
  say "UI build"

  if [ -z "${API_URL:-}" ]; then
    require_azure
    read_outputs
  fi
  local tenant_id client_id
  tenant_id=$(az account show --query tenantId -o tsv)
  client_id="${APP_CLIENT_ID:-$(az ad app list --display-name "$ENTRA_APP_NAME" --query "[0].appId" -o tsv)}"
  [ -n "$client_id" ] || fail "The app registration does not exist yet. Run: ./deploy.sh api"

  # These identify the tenant and app to Microsoft's sign-in page. Every single-page app
  # ships them to the browser; they are not secrets, but they stay out of the repository.
  cat > order-tracker-ui/.env.production <<ENV
VITE_API_URL=$API_URL
VITE_AUTH_MODE=entra
VITE_ENTRA_TENANT_ID=$tenant_id
VITE_ENTRA_CLIENT_ID=$client_id
ENV

  (cd order-tracker-ui && npm ci && npm run build)

  say "UI publish (S3 + CloudFront)"
  aws s3 sync order-tracker-ui/dist/ "s3://$S3_BUCKET/" --delete --region "$AWS_REGION"

  local dist_id
  dist_id=$(aws cloudfront list-distributions \
    --query "DistributionList.Items[?Origins.Items[0].DomainName=='$S3_BUCKET.s3.$AWS_REGION.amazonaws.com'].Id | [0]" \
    --output text)
  if [ -z "$dist_id" ] || [ "$dist_id" = "None" ]; then
    fail "No CloudFront distribution serves s3://$S3_BUCKET. It is created once by hand; see README."
  fi
  # Serve the new build straight away instead of waiting for cached files to expire.
  aws cloudfront create-invalidation --distribution-id "$dist_id" --paths "/*" >/dev/null
  echo "UI published: $UI_ORIGIN"
}

status() {
  require_azure
  read_outputs
  say "Where things are"
  echo "UI:   $UI_ORIGIN"
  echo "API:  $API_URL   (Swagger: $API_URL/swagger)"
  if [ "$(api_state)" = "Stopped" ]; then
    echo "      STOPPED. The budget stops the API when the month's spend reaches ${STOP_API_AT_PERCENT}% of \$${BUDGET_AMOUNT}."
    echo "      Start it again with: ./deploy.sh start"
  fi

  say "Azure cost this month (amount, service, currency)"
  local sub
  sub=$(az account show --query id -o tsv)
  az rest --method POST \
    --uri "https://management.azure.com/subscriptions/$sub/providers/Microsoft.CostManagement/query?api-version=2023-11-01" \
    --headers "Content-Type=application/json" \
    --body '{"type":"ActualCost","timeframe":"MonthToDate","dataset":{"granularity":"None","aggregation":{"totalCost":{"name":"Cost","function":"Sum"}},"grouping":[{"type":"Dimension","name":"ServiceName"}]}}' \
    --query "properties.rows" -o tsv 2>/dev/null \
    || echo "(Cost data is not available yet. A new subscription can take a day or two.)"

  say "Free database allowance left this month (vCore-seconds, of 100,000)"
  az monitor metrics list \
    --resource "/subscriptions/$sub/resourceGroups/$RESOURCE_GROUP/providers/Microsoft.Sql/servers/$SQL_SERVER/databases/$DATABASE" \
    --metric free_amount_remaining --interval PT1H --aggregation Minimum \
    --query "value[0].timeseries[0].data[-1].minimum" -o tsv 2>/dev/null \
    || echo "(Azure does not report this for the database yet. The portal shows it: SQL database > Overview > Free amount remaining.)"
}

case "${1:-}" in
  api)    deploy_api ;;
  ui)     deploy_ui ;;
  all)    deploy_api; deploy_ui ;;
  grant)  [ $# -eq 3 ] || fail "Usage: ./deploy.sh grant USER Manager|Viewer"
          require_azure; grant_role "$2" "$3" ;;
  status) status ;;
  start)  start_api ;;
  *)      sed -n '4,18p' "$0" | sed 's/^# \{0,1\}//'; exit 1 ;;
esac

echo ""
echo "Done."
