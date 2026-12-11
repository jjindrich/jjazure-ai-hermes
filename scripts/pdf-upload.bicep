targetScope = 'resourceGroup'

param location string = 'swedencentral'
@description('Client ID of a separate public-client app registration supporting personal Microsoft accounts.')
param oneDriveClientId string
@description('Approved alias-to-folder-ID mapping from the C# setup command. An empty map disables uploads.')
param approvedFolders object = {}
@description('Region for the dedicated ACA environment and VNet. The registry and vault stay in location.')
param acaLocation string = location
@description('Versioned ACR image tag. Leave empty to provision the registry, vault and identity before publishing the first image.')
param imageTag string = ''
@description('Key Vault version of pdf-upload-api-key to pin. Empty follows the latest version.')
param apiKeySecretVersion string = ''

var suffix = uniqueString(resourceGroup().id)
var deployApp = !empty(imageTag)
var port = 8080
var acrPullRole = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d')
var vaultSecretsOfficerRole = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7')

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-jjai-pdf-${suffix}'
  location: location
}

resource registry 'Microsoft.ContainerRegistry/registries@2025-11-01' = {
  name: 'acrjjaipdf${suffix}'
  location: location
  sku: { name: 'Basic' }
  properties: {
    adminUserEnabled: false
    roleAssignmentMode: 'LegacyRegistryPermissions'
    policies: {
      azureADAuthenticationAsArmPolicy: { status: 'enabled' }
    }
  }
}

resource registryAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(registry.id, identity.id, acrPullRole)
  scope: registry
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: acrPullRole
  }
}

resource network 'Microsoft.Network/virtualNetworks@2024-05-01' = {
  name: 'vnet-jjai-pdf-${uniqueString(resourceGroup().id, acaLocation)}'
  location: acaLocation
  properties: {
    addressSpace: { addressPrefixes: ['10.72.0.0/27'] }
    subnets: [
      {
        name: 'aca'
        properties: {
          addressPrefix: '10.72.0.0/27'
          delegations: [
            { name: 'container-apps', properties: { serviceName: 'Microsoft.App/environments' } }
          ]
          serviceEndpoints: [
            { service: 'Microsoft.KeyVault' }
          ]
        }
      }
    ]
  }
}

var acaSubnetId = '${network.id}/subnets/aca'

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: 'kv-jjaipdf-${suffix}'
  location: location
  properties: {
    tenantId: tenant().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enablePurgeProtection: true
    publicNetworkAccess: 'Enabled'
    networkAcls: {
      bypass: 'None'
      defaultAction: 'Deny'
      virtualNetworkRules: [
        { id: acaSubnetId }
      ]
      ipRules: []
    }
  }
}

resource vaultAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, identity.id, vaultSecretsOfficerRole)
  scope: vault
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: vaultSecretsOfficerRole
  }
}

resource environment 'Microsoft.App/managedEnvironments@2025-01-01' = if (deployApp) {
  name: 'cae-jjai-pdf-${uniqueString(resourceGroup().id, acaLocation)}'
  location: acaLocation
  properties: {
    vnetConfiguration: { infrastructureSubnetId: acaSubnetId }
    workloadProfiles: [
      { name: 'Consumption', workloadProfileType: 'Consumption' }
    ]
    appLogsConfiguration: { destination: 'azure-monitor' }
  }
}

resource app 'Microsoft.App/containerApps@2025-01-01' = if (deployApp) {
  name: 'jjai-pdf-upload'
  location: acaLocation
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${identity.id}': {} }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        allowInsecure: false
        targetPort: port
        transport: 'auto'
      }
      registries: [
        { server: registry.properties.loginServer, identity: identity.id }
      ]
      secrets: [
        {
          name: 'upload-key'
          keyVaultUrl: '${vault.properties.vaultUri}secrets/pdf-upload-api-key${empty(apiKeySecretVersion) ? '' : '/${apiKeySecretVersion}'}'
          identity: identity.id
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'pdf-upload'
          image: '${registry.properties.loginServer}/jjai-pdf-upload:${imageTag}'
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [
            { name: 'AZURE_CLIENT_ID', value: identity.properties.clientId }
            { name: 'KEY_VAULT_URL', value: vault.properties.vaultUri }
            { name: 'ONEDRIVE_CLIENT_ID', value: oneDriveClientId }
            { name: 'PDF_UPLOAD_FOLDERS', value: string(approvedFolders) }
            { name: 'PDF_UPLOAD_API_KEY', secretRef: 'upload-key' }
          ]
          probes: [
            {
              type: 'Readiness'
              httpGet: { path: '/healthz', port: port }
            }
          ]
        }
      ]
      scale: {
        minReplicas: 0
        maxReplicas: 1
      }
    }
  }
  dependsOn: [registryAccess, vaultAccess]
}

output registryName string = registry.name
output vaultName string = vault.name
output uploadHost string = deployApp ? app!.properties.configuration.ingress.fqdn : ''
