// Subscription-scope entry point for `azd up`.
// Creates the resource group and delegates everything else to main-resources.bicep.
targetScope = 'subscription'

@minLength(1)
@maxLength(64)
@description('Name of the azd environment. Used to derive resource names and tags.')
param environmentName string

@allowed([
  'australiaeast'
  'brazilsouth'
  'canadacentral'
  'canadaeast'
  'centralus'
  'eastus'
  'eastus2'
  'francecentral'
  'germanywestcentral'
  'italynorth'
  'japaneast'
  'koreacentral'
  'northcentralus'
  'northeurope'
  'norwayeast'
  'polandcentral'
  'southafricanorth'
  'southcentralus'
  'southeastasia'
  'southindia'
  'spaincentral'
  'swedencentral'
  'switzerlandnorth'
  'switzerlandwest'
  'uaenorth'
  'uksouth'
  'westeurope'
  'westus'
  'westus3'
])
@description('Primary Azure region for the resource group and non-AOAI resources. Model availability and quota are verified separately in aoaiLocation.')
param location string

@allowed([
  'australiaeast'
  'brazilsouth'
  'canadacentral'
  'canadaeast'
  'centralus'
  'eastus'
  'eastus2'
  'francecentral'
  'germanywestcentral'
  'italynorth'
  'japaneast'
  'koreacentral'
  'northcentralus'
  'northeurope'
  'norwayeast'
  'polandcentral'
  'southafricanorth'
  'southcentralus'
  'southeastasia'
  'southindia'
  'spaincentral'
  'swedencentral'
  'switzerlandnorth'
  'switzerlandwest'
  'uaenorth'
  'uksouth'
  'westeurope'
  'westus'
  'westus3'
])
@description('Azure region for the Azure OpenAI account. Verify the selected model/version and available GlobalStandard quota in this region before deployment. May differ from location. Default: swedencentral.')
param aoaiLocation string = 'swedencentral'

@allowed(['B1', 'B2', 'B3', 'S1', 'S2', 'S3', 'P0V3', 'P1V3', 'P2V3', 'P3V3'])
@description('App Service Plan SKU. B1 (~$13/mo) is the recommended evaluation default; P0V3 matches production.')
param appServicePlanSku string = 'B1'

@description('Azure OpenAI model name to deploy. The default gpt-6.1-terra supports the Responses API used by this agent; verify availability in aoaiLocation.')
param aoaiModelName string = 'gpt-6.1-terra'

@description('Azure OpenAI model version. Must match the model name: gpt-6.1-terra = 2026-10-26.')
param aoaiModelVersion string = '2026-10-26'

@description('Azure OpenAI deployment name surfaced as `AzureOpenAI__DeploymentName` to the app.')
param aoaiDeploymentName string = 'gpt-6.1-terra'

@description('Azure OpenAI GlobalStandard deployment capacity in model-specific quota units. For gpt-6.1-terra, 1000 units corresponds to 1M tokens/minute. Verify unallocated quota for the model, SKU and region; quota already assigned to other deployments is not available, and quota is per model, so the quota of another model does not cover gpt-6.1-terra. Lower this value when needed. The service is billed by usage, not reserved throughput.')
param aoaiModelCapacity int = 1000

@description('Model deployment service tier. "Default" is standard processing. "Priority" is billed at a premium and requires a model/version that supports it; gpt-6.1-terra 2026-10-26 is not listed as supporting it (gpt-6-sol 2026-09-22 is, on GlobalStandard).')
@allowed(['Default', 'Priority'])
param aoaiServiceTier string = 'Default'

@description('Reasoning effort surfaced as `AzureOpenAI__ReasoningEffort`. Agent turns are dominated by model time, and a round at medium takes a fraction of the time it takes at xhigh. CI deployments override this with the effort the live evaluation gate actually tested.')
@allowed(['low', 'medium', 'high', 'xhigh'])
param aoaiReasoningEffort string = 'medium'

@description('Give the agent the model\'s hosted web search tool (`AzureOpenAI__WebSearch`) for recent public information such as announcements and new model or region availability. Search queries go to Bing grounding, which is outside the Azure data boundary; set false to keep every call inside it.')
param aoaiWebSearch bool = true

@description('Optional resource ID of an existing Azure OpenAI account to reuse instead of creating a new one. When set, `aoaiLocation` is ignored. The model deployment must already exist unless `deployModelOnExistingAccount` is true.')
param existingAoaiResourceId string = ''

@description('When reusing an existing account, create or update the configured model deployment on it. Requires deployment rights and unallocated model-specific quota on that account.')
param deployModelOnExistingAccount bool = false

@description('Entra ID multi-tenant app registration client ID. Created automatically by the preprovision hook if empty.')
param entraAppId string = ''

@secure()
@description('Entra ID app registration client secret. Created automatically by the preprovision hook if empty.')
param entraClientSecret string = ''

@description('Entra tenant ID for OAuth — `common` for multi-tenant. Leave default unless restricting to a single tenant.')
param entraTenantId string = 'common'

@description('Repository (owner/name) that receives in-app feedback issues. Empty uses the upstream sample repository.')
param githubFeedbackRepository string = ''

@description('Client ID or app ID of a GitHub App installed on the feedback repository with Issues read and write. Empty makes the feedback form open a prefilled GitHub issue instead.')
param githubFeedbackAppId string = ''

@secure()
@description('That GitHub App\'s private key (PEM, or base64 of the PEM).')
param githubFeedbackPrivateKey string = ''

@description('Client ID of a GitHub App that lets each user connect their GitHub account (Connect GitHub) to read GitHub\'s billing API with their own GitHub roles. Register it with the callback URL `https://<host>/auth/github/callback` and read-only billing permissions; see the README. Empty leaves the GitHub connection off.')
param githubClientId string = ''

@secure()
@description('That GitHub App\'s client secret. The connection needs both values.')
param githubClientSecret string = ''

@description('Optional custom domain to serve the app on, e.g. contoso.com. When set, an Azure DNS zone is created with the apex/www/asuid/CAA/SPF/DMARC records already in place, and the app marks every other hostname noindex. You must then delegate the domain to the returned nameservers at your registrar and bind the hostnames — see .github/skills/migrate-tenant/SKILL.md. Empty skips all DNS.')
param customDomainName string = ''

@description('Mailbox for DMARC aggregate reports and CAA violation reports on the custom domain. Ignored when customDomainName is empty.')
param dmarcReportEmail string = ''

@description('Apply CanNotDelete locks to the DNS zone. Leave false for evaluation deployments so `azd down` tears the environment down cleanly; set true for a long-lived production domain where an accidental delete would mean a registrar change and DNS re-propagation.')
param enableDeleteLocks bool = false

@description('Mailbox notified by the FinOps-PublicEndpoint-Down alert when the public URL (custom domain when set) fails from several locations or its certificate nears expiry. Empty leaves the alert with no recipient, so a DNS or certificate outage goes unnoticed. Set it for any long-lived deployment.')
param alertEmail string = ''

@description('Comma-separated App Service inbound VIPs for the custom domain apex A record. Only knowable after the web app exists, so leave empty on the first `azd up` — the zone is created without an apex record and the runbook adds them. Ignored when customDomainName is empty.')
param appServiceInboundIp string = ''

@description('Optional preview deployment slot name, e.g. `test`. Creates the slot with its own managed identity, grants that identity AcrPull and Foundry User, and lets postprovision register its OAuth redirect URIs and federated credential. Requires an S* or P*V3 appServicePlanSku. Empty creates no slot.')
param previewSlotName string = ''

@description('Comma-separated GitHub OIDC subjects for a deploy identity that can push images and update only the preview slot, e.g. `repo:OWNER/REPO:environment:test`. Requires previewSlotName. Empty creates no identity.')
param previewDeploySubjects string = ''

var previewDeploySubjectList = filter(map(split(previewDeploySubjects, ','), subject => trim(subject)), subject => !empty(subject))

var tags = {
  'azd-env-name': environmentName
  application: 'azure-finops-agent'
}

// Globally-unique short token derived from sub + env so multiple users in the
// same subscription/region don't collide on resource names (ACR, Web App).
var resourceToken = toLower(uniqueString(subscription().id, environmentName, location))

resource rg 'Microsoft.Resources/resourceGroups@2023-07-01' = {
  name: 'rg-${environmentName}'
  location: location
  tags: tags
}

module resources 'main-resources.bicep' = {
  name: 'finops-resources'
  scope: rg
  params: {
    location: location
    aoaiLocation: aoaiLocation
    resourceToken: resourceToken
    tags: tags
    appServicePlanSku: appServicePlanSku
    aoaiModelName: aoaiModelName
    aoaiModelVersion: aoaiModelVersion
    aoaiDeploymentName: aoaiDeploymentName
    aoaiModelCapacity: aoaiModelCapacity
    aoaiServiceTier: aoaiServiceTier
    aoaiReasoningEffort: aoaiReasoningEffort
    aoaiWebSearch: aoaiWebSearch
    existingAoaiResourceId: existingAoaiResourceId
    deployModelOnExistingAccount: deployModelOnExistingAccount
    entraAppId: entraAppId
    entraClientSecret: entraClientSecret
    entraTenantId: entraTenantId
    githubFeedback: {
      repository: githubFeedbackRepository
      appId: githubFeedbackAppId
      privateKey: githubFeedbackPrivateKey
    }
    githubConnection: {
      clientId: githubClientId
      clientSecret: githubClientSecret
    }
    customDomainName: customDomainName
    dmarcReportEmail: dmarcReportEmail
    enableDeleteLocks: enableDeleteLocks
    alertEmail: alertEmail
    appServiceInboundIp: appServiceInboundIp
    previewSlotName: previewSlotName
    previewDeploySubjects: previewDeploySubjectList
  }
}

// ── Outputs ─────────────────────────────────────────────────────────────────
// Surfaced to `azd env` so hooks (and the user) can consume them.

output AZURE_LOCATION string = location
output AZURE_RESOURCE_GROUP string = rg.name
output AZURE_TENANT_ID string = subscription().tenantId
output AZURE_SUBSCRIPTION_ID string = subscription().subscriptionId

output AZURE_CONTAINER_REGISTRY_NAME string = resources.outputs.acrName
output AZURE_CONTAINER_REGISTRY_LOGIN_SERVER string = resources.outputs.acrLoginServer
output AZURE_CONTAINER_REGISTRY_IMAGE string = resources.outputs.containerImageName

output WEB_APP_NAME string = resources.outputs.webAppName
output WEB_APP_HOSTNAME string = resources.outputs.webAppHostname
output WEB_APP_URL string = resources.outputs.webAppUrl
output WEB_APP_PRINCIPAL_ID string = resources.outputs.webAppPrincipalId
// Empty unless previewSlotName was set.
output WEB_APP_SLOT_NAME string = resources.outputs.webAppSlotName
output WEB_APP_SLOT_HOSTNAME string = resources.outputs.webAppSlotHostname
output WEB_APP_SLOT_PRINCIPAL_ID string = resources.outputs.webAppSlotPrincipalId
// Client ID for the feature workflow's AZURE_CLIENT_ID secret; empty without previewDeploySubjects.
output PREVIEW_DEPLOY_CLIENT_ID string = resources.outputs.previewDeployClientId

output AZURE_OPENAI_ENDPOINT string = resources.outputs.aoaiEndpoint
output AZURE_OPENAI_DEPLOYMENT_NAME string = resources.outputs.aoaiDeploymentName

output APPLICATIONINSIGHTS_CONNECTION_STRING string = resources.outputs.appInsightsConnectionString
output AZURE_LOG_ANALYTICS_WORKSPACE_ID string = resources.outputs.logAnalyticsWorkspaceId

output AZURE_CUSTOM_DOMAIN string = resources.outputs.customDomainName
output AZURE_DNS_NAME_SERVERS array = resources.outputs.dnsNameServers
