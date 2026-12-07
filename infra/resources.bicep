// The resources inside the resource group. See main.bicep.

param location string
param sqlLocation string
param apiImage string
param entraClientId string
param sqlAdminLogin string
param sqlAdminObjectId string
param allowedOrigin string

// Storage, SQL and Key Vault names are global, so they carry a suffix derived from the
// subscription. The same subscription always gets the same names.
var suffix = uniqueString(subscription().id, resourceGroup().id)
var databaseName = 'OrderTracker'

// Built-in role IDs (the same in every tenant).
var storageBlobDataContributor = 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'
var keyVaultSecretsUser = '4633458b-17de-408a-b874-0445c86b69e6'

// ---------------------------------------------------------------------------
// Identity: the one identity the API runs as. Storage, Key Vault and the database
// each grant it access by name, so no password or key exists for the app to hold.
// ---------------------------------------------------------------------------
resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'order-tracker-api'
  location: location
}

// ---------------------------------------------------------------------------
// Blob Storage: uploaded import files, order exports and order attachments.
// ---------------------------------------------------------------------------
resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: 'otfiles${suffix}'
  location: location
  kind: 'StorageV2'
  sku: {
    name: 'Standard_LRS'
  }
  properties: {
    accessTier: 'Hot'
    supportsHttpsTrafficOnly: true
    minimumTlsVersion: 'TLS1_2'
    // No anonymous reads, and no account keys or SAS signed with them: the only way in
    // is an Entra identity with a role on this account.
    allowBlobPublicAccess: false
    allowSharedKeyAccess: false
    defaultToOAuthAuthentication: true
  }
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: storage
  name: 'default'
}

resource containers 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = [
  for name in ['imports', 'exports', 'attachments']: {
    parent: blobService
    name: name
    properties: {
      publicAccess: 'None'
    }
  }
]

// Exports can always be generated again, so they are cleaned up after a week.
resource lifecycle 'Microsoft.Storage/storageAccounts/managementPolicies@2023-05-01' = {
  parent: storage
  name: 'default'
  properties: {
    policy: {
      rules: [
        {
          name: 'delete-old-exports'
          enabled: true
          type: 'Lifecycle'
          definition: {
            filters: {
              blobTypes: ['blockBlob']
              prefixMatch: ['exports/']
            }
            actions: {
              baseBlob: {
                delete: {
                  daysAfterModificationGreaterThan: 7
                }
              }
            }
          }
        }
      ]
    }
  }
}

resource storageAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: storage
  name: guid(storage.id, identity.id, storageBlobDataContributor)
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', storageBlobDataContributor)
  }
}

// ---------------------------------------------------------------------------
// Azure SQL Database, free offer: 100,000 vCore-seconds and 32 GB a month at no charge.
// AutoPause means that when the month's allowance is used up the database stops until
// the next month. It is never billed. (The alternative, BillOverUsage, cannot be undone.)
// ---------------------------------------------------------------------------
resource sqlServer 'Microsoft.Sql/servers@2023-08-01' = {
  name: 'order-tracker-sql-${suffix}'
  location: sqlLocation
  properties: {
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
    // Entra-only: the server has no SQL logins and no admin password at all.
    administrators: {
      administratorType: 'ActiveDirectory'
      azureADOnlyAuthentication: true
      principalType: 'User'
      login: sqlAdminLogin
      sid: sqlAdminObjectId
      tenantId: subscription().tenantId
    }
  }
}

resource database 'Microsoft.Sql/servers/databases@2023-08-01' = {
  parent: sqlServer
  name: databaseName
  location: sqlLocation
  sku: {
    name: 'GP_S_Gen5'
    tier: 'GeneralPurpose'
    family: 'Gen5'
    capacity: 2
  }
  properties: {
    useFreeLimit: true
    freeLimitExhaustionBehavior: 'AutoPause'
    // Serverless: pauses when idle and bills (against the allowance) per second. The free
    // offer only accepts the default auto-pause delay of one hour, so it is not set here.
    minCapacity: json('0.5')
    maxSizeBytes: 34359738368
    requestedBackupStorageRedundancy: 'Local'
    zoneRedundant: false
  }
}

// Lets Azure-hosted callers reach the server's public endpoint; the Container App has no
// fixed address. This is a network rule only. Getting in still needs an Entra identity
// that the database knows. (A private endpoint would close it but has an hourly charge.)
resource allowAzureServices 'Microsoft.Sql/servers/firewallRules@2023-08-01' = {
  parent: sqlServer
  name: 'AllowAllWindowsAzureIps'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

// ---------------------------------------------------------------------------
// Key Vault: the settings the API loads at startup. With managed identity and a public
// sign-in client there are no passwords to keep, so these are identifiers and addresses.
// Holding them here keeps tenant-specific values out of the repo and the image.
// ---------------------------------------------------------------------------
resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: 'ot-kv-${suffix}'
  location: location
  properties: {
    tenantId: subscription().tenantId
    sku: {
      family: 'A'
      name: 'standard'
    }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
  }
}

resource tenantIdSetting 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'Entra--TenantId'
  properties: {
    value: subscription().tenantId
  }
}

resource clientIdSetting 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'Entra--ClientId'
  properties: {
    value: entraClientId
  }
}

resource blobUriSetting 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'Storage--BlobServiceUri'
  properties: {
    value: storage.properties.primaryEndpoints.blob
  }
}

resource connectionStringSetting 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'ConnectionStrings--DefaultConnection'
  properties: {
    // No password: the identity named in User Id signs in with a token Azure issues to it.
    value: 'Server=tcp:${sqlServer.properties.fullyQualifiedDomainName},1433;Database=${databaseName};Authentication=Active Directory Managed Identity;User Id=${identity.properties.clientId};Encrypt=True;TrustServerCertificate=False;Connect Timeout=60'
  }
}

resource vaultAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: vault
  name: guid(vault.id, identity.id, keyVaultSecretsUser)
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', keyVaultSecretsUser)
  }
}

// ---------------------------------------------------------------------------
// Logs: the first 5 GB a month are free. The daily cap keeps a noisy bug inside that.
// ---------------------------------------------------------------------------
resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'order-tracker-logs'
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
    workspaceCapping: {
      dailyQuotaGb: json('0.15')
    }
  }
}

// ---------------------------------------------------------------------------
// Container Apps: the API. Scales to zero replicas when idle (no charge while at zero)
// and never above one, so the worst case is one small replica running all month.
// ---------------------------------------------------------------------------
resource environment 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: 'order-tracker-env'
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logs.properties.customerId
        sharedKey: logs.listKeys().primarySharedKey
      }
    }
    workloadProfiles: [
      {
        name: 'Consumption'
        workloadProfileType: 'Consumption'
      }
    ]
    zoneRedundant: false
  }
}

resource api 'Microsoft.App/containerApps@2024-03-01' = {
  name: 'order-tracker-api'
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identity.id}': {}
    }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        allowInsecure: false
        transport: 'auto'
      }
      // The image is public on GitHub's registry, so no registry credentials are stored.
    }
    template: {
      containers: [
        {
          name: 'api'
          image: apiImage
          resources: {
            cpu: json('0.25')
            memory: '0.5Gi'
          }
          env: [
            {
              name: 'KeyVault__Uri'
              value: vault.properties.vaultUri
            }
            {
              // Tells the Azure SDK which managed identity to sign in as.
              name: 'AZURE_CLIENT_ID'
              value: identity.properties.clientId
            }
            {
              name: 'CORS_ALLOWED_ORIGINS'
              value: allowedOrigin
            }
          ]
          probes: [
            {
              // /health does not touch the database, so probes never wake it.
              type: 'Startup'
              httpGet: {
                path: '/health'
                port: 8080
              }
              periodSeconds: 3
              failureThreshold: 40
            }
          ]
        }
      ]
      scale: {
        minReplicas: 0
        maxReplicas: 1
        rules: [
          {
            name: 'http'
            http: {
              metadata: {
                concurrentRequests: '50'
              }
            }
          }
        ]
      }
    }
  }
  dependsOn: [
    tenantIdSetting
    clientIdSetting
    blobUriSetting
    connectionStringSetting
    vaultAccess
    storageAccess
  ]
}

// ---------------------------------------------------------------------------
// Automatic stop: Azure has no spending cap on pay-as-you-go, so the budget in main.bicep
// calls this action group when the month's spend reaches its stop threshold. The action
// group runs a Logic App whose only step is to stop the Container App, the one resource
// here that can bill more than pennies. A stopped app runs no replicas and costs nothing.
// Start it again with: ./deploy.sh start
//
// The Logic App signs in to Azure as its own managed identity, and that identity holds a
// custom role that allows exactly one action on exactly one resource: stop this app.
// Logic Apps bills per run (the first 4,000 actions a month are free), so this is free
// while it waits and free when it fires.
// ---------------------------------------------------------------------------
resource stopApi 'Microsoft.Logic/workflows@2019-05-01' = {
  name: 'order-tracker-stop-api'
  location: location
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    state: 'Enabled'
    definition: {
      '$schema': 'https://schema.management.azure.com/providers/Microsoft.Logic/schemas/2016-06-01/workflowdefinition.json#'
      contentVersion: '1.0.0.0'
      triggers: {
        budget: {
          type: 'Request'
          kind: 'Http'
          inputs: {
            schema: {}
          }
        }
      }
      actions: {
        stop_container_app: {
          type: 'Http'
          inputs: {
            method: 'POST'
            uri: '${az.environment().resourceManager}${substring(api.id, 1)}/stop?api-version=2024-03-01'
            authentication: {
              type: 'ManagedServiceIdentity'
              audience: az.environment().resourceManager
            }
          }
          // Azure answers "accepted" and stops the app in the background. Without this the
          // Logic App would poll for the result, which its one-action role cannot read.
          operationOptions: 'DisableAsyncPattern'
        }
      }
    }
  }
}

resource stopApiRole 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: guid(resourceGroup().id, 'stop-api')
  properties: {
    roleName: 'Order Tracker: stop the API (${suffix})'
    description: 'Stop the Order Tracker container app. Nothing else.'
    type: 'CustomRole'
    assignableScopes: [resourceGroup().id]
    permissions: [
      {
        actions: ['Microsoft.App/containerApps/stop/action']
        notActions: []
      }
    ]
  }
}

resource stopApiAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: api
  name: guid(api.id, stopApi.id, stopApiRole.id)
  properties: {
    principalId: stopApi.identity.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: stopApiRole.id
  }
}

resource stopApiActions 'Microsoft.Insights/actionGroups@2023-01-01' = {
  name: 'order-tracker-stop-api'
  location: 'Global'
  properties: {
    groupShortName: 'ot-stop-api'
    enabled: true
    logicAppReceivers: [
      {
        name: 'stop-api'
        resourceId: stopApi.id
        // The address Azure calls to run the Logic App. It is read from Azure at deploy
        // time and stored only in the action group, never in this repository.
        callbackUrl: listCallbackUrl('${stopApi.id}/triggers/budget', '2019-05-01').value
        useCommonAlertSchema: false
      }
    ]
  }
}

output apiUrl string = 'https://${api.properties.configuration.ingress.fqdn}'
output containerAppName string = api.name
output stopActionGroupId string = stopApiActions.id
output sqlServerName string = sqlServer.name
output sqlServerFqdn string = sqlServer.properties.fullyQualifiedDomainName
output databaseName string = databaseName
output identityName string = identity.name
output identityClientId string = identity.properties.clientId
output keyVaultName string = vault.name
output storageAccountName string = storage.name
