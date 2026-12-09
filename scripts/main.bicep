targetScope = 'resourceGroup'

param groupName string = 'jjsandbox-gr1'
param location string = 'swedencentral'
@description('Leave false for the existing group; do not overwrite its regional settings.')
param createGroup bool = false
@description('Application (client) ID, not the Entra application object ID.')
param clientId string = '3558151f-cbd2-4603-a486-8997501bc835'

resource group 'Microsoft.App/sandboxGroups@2026-02-01-preview' = if (createGroup) {
  name: groupName
  location: location
  identity: { type: 'SystemAssigned' }
  properties: { enableDetailedMetrics: true }
}

var bundle = 'jjai-egress'
var tenantId = tenant().tenantId
var authority = uri(environment().authentication.loginEndpoint, tenantId)
func authorization(bundleName string, key string, format string) object => {
  type: 'Transform'
  headers: [
    {
      operation: 'Set'
      name: 'Authorization'
      valueRef: {
        secretRef: {
          secretId: bundleName
          secretKey: key
          format: format
        }
      }
    }
  ]
}

output sandboxGroup string = groupName
output region string = location
// The regional data plane assigns the disk image ID and sandbox UUID, not ARM.
output sandbox object = {
  labels: { name: 'jjaihermes', app: 'jjai-hermes-webapp' }
  entrypoint: [ '/opt/jjai/start.sh' ]
  cmd: []
  resources: { cpu: '1000m', memory: '2048Mi', disk: '20480Mi' }
  lifecycle: {
    autoSuspendPolicy: { enabled: true, interval: 120, mode: 'Memory' }
    autoDeletePolicy: { enabled: false }
  }
  ports: [
    // OnDemand = portal "Auto-start stopped sandbox on incoming traffic" (wake on URL).
    { port: 9120, activationMode: 'OnDemand', auth: { anonymous: true } }
  ]
  environment: {
    // The pinned plugin selects its OAuth exchange branch by prefix. This is not a credential.
    COPILOT_GITHUB_TOKEN: 'gho_egress_placeholder'
    HERMES_DASHBOARD_OIDC_ISSUER: '${authority}/v2.0'
    HERMES_DASHBOARD_OIDC_CLIENT_ID: clientId
  }
  egressPolicy: {
    // Preserve web research for trip planning. Only the exact matches below receive credentials.
    defaultAction: 'Allow'
    trafficInspection: 'Full'
    rules: [
      {
        name: 'copilot-token-exchange'
        match: { host: 'api.github.com', scheme: 'https', path: '/copilot_internal/v2/token', methods: [ 'GET' ] }
        action: authorization(bundle, 'github-oauth', 'token {value}')
      }
      {
        name: 'entra-token-exchange'
        match: { host: split(authority, '/')[2], scheme: 'https', path: '/${tenantId}/oauth2/v2.0/token', methods: [ 'POST' ] }
        action: authorization(bundle, 'oidc-basic', 'Basic {value}')
      }
    ]
  }
}
