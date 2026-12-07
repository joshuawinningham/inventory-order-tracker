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

@description('Where the spending alerts go. Empty sends no email; the automatic stop still works.')
param budgetEmail string = ''

@description('Monthly budget in USD. Alerts fire at 10%, 50% and 100% of it.')
param budgetAmount int = 10

@description('Percent of the budget at which the API is stopped automatically. 50% of $10 is $5.')
@minValue(1)
@maxValue(100)
param stopApiAtPercent int = 50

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

// Azure has no hard spending cap on pay-as-you-go, so the budget does two things: it sends
// email, and at the stop threshold it calls the action group in resources.bicep, which
// stops the API. It covers the whole subscription so the emails also catch anything
// created outside this template.
//
// The stop is not instant. Azure evaluates budgets about once a day on cost data that is
// 8 to 24 hours old, so spending can run roughly a day past the threshold before it fires.
var stopNotification = {
  stopApi: {
    enabled: true
    operator: 'GreaterThanOrEqualTo'
    threshold: stopApiAtPercent
    thresholdType: 'Actual'
    contactEmails: []
    contactGroups: [app.outputs.stopActionGroupId]
  }
}

var emailNotifications = {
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

resource budget 'Microsoft.Consumption/budgets@2023-11-01' = {
  name: 'order-tracker-monthly'
  properties: {
    category: 'Cost'
    amount: budgetAmount
    timeGrain: 'Monthly'
    timePeriod: {
      startDate: budgetStart
    }
    notifications: union(stopNotification, empty(budgetEmail) ? {} : emailNotifications)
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
