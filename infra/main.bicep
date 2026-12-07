// Everything the API needs in Azure, plus a spending alert.
//
// Deployed at subscription level so it can create the resource group and the budget:
//   ./deploy.sh setup
//
// Cost design: every resource here is either inside a monthly free allowance or billed
// per use at fractions of a cent, and nothing has a fixed monthly fee. See README.

targetScope = 'subscription'

@description('Region for everything except (optionally) the database.')
param location string = 'centralus'

@description('Region for the SQL server. New subscriptions are sometimes refused SQL in a busy region.')
param sqlLocation string = location

param resourceGroupName string = 'order-tracker'

@description('Container image for the API, built by GitHub Actions. Must be publicly pullable.')
param apiImage string

@description('Client ID of the Entra app registration created by infra/entra-setup.sh.')
param entraClientId string

@description('Sign-in name of the person who administers the database (applies migrations).')
param sqlAdminLogin string

@description('Entra object ID of that person.')
param sqlAdminObjectId string

@description('Origin of the React app (the CloudFront URL), allowed to call the API from a browser.')
param allowedOrigin string

@description('Where the spending alerts go. Empty skips the budget.')
param budgetEmail string = ''

@description('Monthly budget in USD. Alerts fire at 10%, 50% and 100% of it.')
param budgetAmount int = 10

@description('Budgets must start on the first of a month.')
param budgetStart string = utcNow('yyyy-MM-01')

resource rg 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: resourceGroupName
  location: location
}

module app 'resources.bicep' = {
  name: 'order-tracker-resources'
  scope: rg
  params: {
    location: location
    sqlLocation: sqlLocation
    apiImage: apiImage
    entraClientId: entraClientId
    sqlAdminLogin: sqlAdminLogin
    sqlAdminObjectId: sqlAdminObjectId
    allowedOrigin: allowedOrigin
  }
}

// A budget only sends email; Azure has no hard spending cap on pay-as-you-go. It covers
// the whole subscription so it also catches anything created outside this template.
resource budget 'Microsoft.Consumption/budgets@2023-11-01' = if (!empty(budgetEmail)) {
  name: 'order-tracker-monthly'
  properties: {
    category: 'Cost'
    amount: budgetAmount
    timeGrain: 'Monthly'
    timePeriod: {
      startDate: budgetStart
    }
    notifications: {
      actual10Percent: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 10
        thresholdType: 'Actual'
        contactEmails: [budgetEmail]
      }
      actual50Percent: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 50
        thresholdType: 'Actual'
        contactEmails: [budgetEmail]
      }
      actual100Percent: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Actual'
        contactEmails: [budgetEmail]
      }
      forecast100Percent: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Forecasted'
        contactEmails: [budgetEmail]
      }
    }
  }
}

output apiUrl string = app.outputs.apiUrl
output containerAppName string = app.outputs.containerAppName
output sqlServerName string = app.outputs.sqlServerName
output sqlServerFqdn string = app.outputs.sqlServerFqdn
output databaseName string = app.outputs.databaseName
output identityName string = app.outputs.identityName
output identityClientId string = app.outputs.identityClientId
output keyVaultName string = app.outputs.keyVaultName
output storageAccountName string = app.outputs.storageAccountName
