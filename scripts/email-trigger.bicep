targetScope = 'resourceGroup'

@description('Existing ACA Sandbox Group name.')
param groupName string = 'jjsandbox-gr1'

@description('Azure region of the sandbox group and Connector Namespace.')
param location string = 'swedencentral'

@description('Existing Connector Namespace (Microsoft.Web/connectorGateways).')
param connectorNamespace string = 'jjsandbox-gr1-connectors-map-egg'

@description('Connection name created under the Connector Namespace for personal Outlook.com.')
@minLength(2)
@maxLength(64)
param outlookConnectionName string = 'outlook-personal'

@description('Trigger configuration name created under the Connector Namespace.')
@minLength(2)
@maxLength(64)
param triggerConfigName string = 'outlook-new-email'

@description('Target JJai sandbox UUID. When empty, only the connection and RBAC are deployed.')
param sandboxId string = ''

@description('Sandbox HTTP ingress port hosting the email trigger listener.')
@minValue(1)
@maxValue(65535)
param triggerPort int = 9121

@description('Personal Outlook.com mail folder watched by OnNewEmailV2.')
param emailFolderPath string = 'Inbox'

@description('When true, only emails with attachments fire the trigger.')
param fetchOnlyWithAttachment bool = false

@description('Polling cadence in minutes for OnNewEmailV2.')
@minValue(1)
@maxValue(1440)
param pollIntervalMinutes int = 60

// Built-in role: Container Apps SandboxGroup Data Owner (required for OnDemand wake via adcproxy.io).
var sandboxGroupDataOwnerRoleId = 'c24cf47c-5077-412d-a19c-45202126392c'
var recurrenceFrequency = pollIntervalMinutes % 60 == 0 ? 'Hour' : 'Minute'
var recurrenceInterval = string(pollIntervalMinutes % 60 == 0 ? pollIntervalMinutes / 60 : pollIntervalMinutes)
var triggerCallbackUrl = empty(sandboxId)
  ? ''
  : 'https://${sandboxId}--${triggerPort}.${location}.adcproxy.io/trigger'

resource group 'Microsoft.App/sandboxGroups@2026-02-01-preview' existing = {
  name: groupName
}

resource gateway 'Microsoft.Web/connectorGateways@2026-05-01-preview' existing = {
  name: connectorNamespace
}

resource outlookConnection 'Microsoft.Web/connectorGateways/connections@2026-05-01-preview' = {
  parent: gateway
  name: outlookConnectionName
  properties: {
    displayName: 'Personal Outlook.com'
    connectorName: 'outlook'
  }
}

resource namespaceDataOwner 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(group.id, gateway.id, sandboxGroupDataOwnerRoleId)
  scope: group
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', sandboxGroupDataOwnerRoleId)
    principalId: gateway.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource emailTrigger 'Microsoft.Web/connectorGateways/triggerConfigs@2026-05-01-preview' = if (!empty(sandboxId)) {
  parent: gateway
  name: triggerConfigName
  location: location
  properties: {
    state: 'Enabled'
    description: 'Wake JJai sandbox on new personal Outlook.com email and forward payload with attachments to port ${triggerPort}.'
    connectionDetails: {
      connectorName: 'outlook'
      connectionName: outlookConnection.name
    }
    operationName: 'OnNewEmailV2'
    parameters: [
      { name: 'folderPath', value: emailFolderPath }
      { name: 'includeAttachments', value: true }
      { name: 'fetchOnlyWithAttachment', value: fetchOnlyWithAttachment }
    ]
    notificationDetails: {
      callbackUrl: triggerCallbackUrl
      httpMethod: 'POST'
      body: '@triggerBody()'
      authentication: {
        type: 'ManagedServiceIdentity'
        audience: 'https://auth.adcproxy.io/'
      }
    }
    metadata: {
      sandboxGroupName: groupName
      sandboxId: sandboxId
      recurrenceFrequency: recurrenceFrequency
      recurrenceInterval: recurrenceInterval
    }
  }
  dependsOn: [
    namespaceDataOwner
  ]
}

output connectorNamespacePrincipalId string = gateway.identity.principalId
output tenantId string = tenant().tenantId
output connectionName string = outlookConnection.name
output connectionResourceId string = outlookConnection.id
output triggerConfigName string = empty(sandboxId) ? '' : triggerConfigName
output triggerCallbackUrl string = triggerCallbackUrl
output triggerPort int = triggerPort
