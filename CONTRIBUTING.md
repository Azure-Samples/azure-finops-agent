# Contributing to Azure FinOps Agent

This project welcomes contributions and suggestions. Most contributions require you to agree to a Contributor License Agreement (CLA) declaring that you have the right to, and actually do, grant us the rights to use your contribution. For details, visit https://cla.opensource.microsoft.com.

When you submit a pull request, a CLA bot will automatically determine whether you need to provide a CLA and decorate the PR appropriately (e.g., status check, comment). Simply follow the instructions provided by the bot. You will only need to do this once across all repos using our CLA.

This project has adopted the [Microsoft Open Source Code of Conduct](https://opensource.microsoft.com/codeofconduct/). For more information see the [Code of Conduct FAQ](https://opensource.microsoft.com/codeofconduct/faq/) or contact [opencode@microsoft.com](mailto:opencode@microsoft.com) with any additional questions or comments.

## How to Contribute

1. Fork this repository.
2. Create a feature branch (`git checkout -b feature/my-feature`).
3. Commit your changes (`git commit -am 'Add my feature'`).
4. Push to the branch (`git push origin feature/my-feature`).
5. Open a Pull Request.

## Branch Naming Convention

New branches must use one of two prefixes (kept simple on purpose):

| Prefix                 | Use                                      |
| ---------------------- | ---------------------------------------- |
| `feature/<short-desc>` | new functionality, refactor, docs, chore |
| `bug/<short-desc>`     | bug fix or hotfix                        |

When maintainer CI is configured, an eligible non-`main` branch push runs the
regression and real AI-evaluation gates before deploying to the existing shared
test slot selected by the `TEST_*` GitHub Actions variables in
[feature.yml](.github/workflows/feature.yml). Infrastructure changes also trigger
this workflow. The slot has its own URL, separate from production; the latest
successful feature deployment owns that shared preview, not a new slot for every
branch. Update the branch from `main` before its last gate run: a merge that changes
no file reuses that run's verdict instead of evaluating the same source again. The branch name is shown in the running app's top-right badge.

The target slot must already exist. Its explicit subscription, resource group,
app, slot resource ID and Azure-reported hostname are validated before writes.
Blank or `production` slot names and production/mismatched verification URLs
are rejected. The advertised preview URL comes from Azure metadata.

The successful evaluation exports the exact commit, model deployment, reasoning
effort and a SHA-256 fingerprint of the normalized model endpoint. Deployment
requires its `AZURE_OPENAI_ENDPOINT` secret to match that fingerprint before
Azure login; there is no model or endpoint fallback. The evaluation endpoint is
the `EVAL_MODEL_ENDPOINT` **secret**, preferably in the protected `ai-evaluation`
environment, not a plain Actions variable.

Settings/image writes are serialized without cancelling an in-flight deployment.
The workflow merges only the three evaluated model settings into the existing
slot with `az webapp config appsettings set`, preserving unrelated settings, the
same pattern production uses. The existing deployment identity needs only slot
configuration (for example, Website Contributor) and registry push access; no
ARM deployment permission is required. The slot identity needs model inference
access. The workflow never grants itself permissions,
creates replacement infrastructure or swaps into production. Effective settings
and the deployed full SHA, build and branch are checked afterward.

The live evaluations run with the evaluation identity, not the slot's own managed
identity. So after the version check, the workflow sends one real anonymous chat
turn through the deployed URL and requires a completed answer. If that fails (for
example, the slot identity lacks **Foundry User** on the Foundry account), the
workflow restores the image and three model settings recorded before its writes
and fails. Production uses the same gate and rollback.

The test environment is a deployment slot on the production web app and App
Service plan, in the same resource group, tenant and Foundry account. A slot has
its own system-assigned identity, separate from the web app's, and a managed
identity cannot be granted Foundry access in another tenant. Before
`azd provision`, set `azd env set AZURE_PREVIEW_SLOT_NAME test` (the plan must be
`S1` or higher). Also set `AZURE_PREVIEW_DEPLOY_SUBJECTS` to the comma-separated
GitHub OIDC subjects for the `test` environment. For the default subject format,
that is `repo:OWNER/REPO:environment:test`; use your repository's customized
subject format if it has one. [infra/modules/preview.bicep](infra/modules/preview.bicep)
then creates:

- the slot, with production's configuration
- AcrPull and Foundry User for the slot identity
- a GitHub deploy identity with Website Contributor on the slot only, Reader on
  the parent web app, and AcrPush

Postprovision registers the slot's OAuth redirect URIs and federated credential.
It also prints the values for the feature workflow's `AZURE_*` secrets and `TEST_*`
variables. To add the slot to an existing production site, deploy only
`infra/modules/preview.bicep` with `az deployment group create` against the site's
resource group. A full provision rewrites the site's image and model settings,
which CI deployments manage.

For validation without deployment, use a manual dispatch with `deploy=false`.
See [live evaluation configuration](tests/LiveEvaluations/README.md) for the
required protected identity, fixtures and exact-revision gate.

## Development Setup

### Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/download)
- [Node.js LTS](https://nodejs.org/)
- Microsoft Entra ID app registration (for Azure tenant data access)

### Building & Running

- **Backend**: .NET 11 minimal API in `src/backend/`
- **Frontend**: Vue 3 + Vite SPA in `src/frontend/`

```powershell
# One-time: Create Entra ID app registration (from the repository root)
./infra/scripts/setup-entra-app.ps1
# Store the output ClientId/ClientSecret via dotnet user-secrets (see README → Running Locally)

# Build the Vue frontend into src/backend/wwwroot/
cd src/frontend
npm ci
npm run build

# Start the .NET backend (must set Development environment)
cd ../backend
$env:ASPNETCORE_ENVIRONMENT="Development"
dotnet run --urls "http://localhost:5000"

# Open http://localhost:5000
```

> **Important**: You must set `ASPNETCORE_ENVIRONMENT=Development` before running. Without it, the app defaults to Production and the OAuth `redirect_uri` will mismatch.

### Local model authorization

The backend uses the local Azure CLI identity for model inference, independently of the user's browser consent for Cost Management and other tools. Verify the tenant, the configured Foundry endpoint and the deployment before troubleshooting an inference `401` or `403`.

`AzureOpenAI:Endpoint` is the Foundry account endpoint (`https://{account}.services.ai.azure.com`); the agent calls its Responses API (`/openai/v1`). A project endpoint (`…/api/projects/{project}`) still works and names its account. Read the account's `customSubDomainName` instead of guessing the hostname.

Have an authorized account owner grant **Foundry User** (formerly Azure AI User) to the CLI identity in the account's tenant, at that account's resource scope only. Management-plane Owner access alone does not grant inference. Do not substitute API keys, broaden the grant to a subscription, or commit account/principal identifiers. [Role assignments can take up to five minutes to become effective](https://learn.microsoft.com/azure/ai-foundry/openai/how-to/managed-identity#assign-role); verify a small synthetic inference request before retrying tenant cost queries.

For privately managed developer access, the equivalent Bicep fragment below assumes your template already declares the existing model account as `modelAccount`. Supply the principal ID locally; do not add a maintainer identity to the sample's shared deployment.

```bicep
param developerPrincipalId string

// Foundry User (formerly Azure AI User)
var inferenceRoleId = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '53ca6127-db72-4b80-b1b0-d745d6d5456d')

resource developerInference 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(modelAccount.id, developerPrincipalId, inferenceRoleId)
  scope: modelAccount
  properties: {
    roleDefinitionId: inferenceRoleId
    principalId: developerPrincipalId
    principalType: 'User'
  }
}
```

### Secrets

Local dev secrets are managed via [`dotnet user-secrets`](https://learn.microsoft.com/aspnet/core/security/app-secrets) — they live outside the repo and cannot be committed by accident. See [README → Run locally](README.md#run-locally) for the full list of keys.

- `appsettings.json` — base config with empty placeholders (committed)
- App Service settings and managed identity — production configuration outside Git

### Managed-device package feeds

Use your organization's approved package source configuration. Check `dotnet nuget list source`, `python -m pip config list`, and `npm config get registry` before troubleshooting restore failures. Preserve existing approved team feeds; do not disable TLS checks or work around registry enforcement.

Keep personal credentials and company-specific feed URLs out of this public sample. Configure approved sources in user-local settings or the build environment. Containers and WSL do not automatically inherit host configuration; supply their approved feed settings explicitly. A newly published package may be quarantined by the feed even when its public release exists.

If dependencies are already installed and manifests have not changed, normal local builds can use `--no-restore`; this is not a substitute for validating an actual restore when dependency versions change.

### Regression Tests

Install Python 3 with `pandas` and `openpyxl` for file-query/report tests. Set `FINOPS_PYTHON` to the interpreter path when it is not the default `python` (Windows) or `python3` (Linux).

From the repository root:

```powershell
dotnet test tests/Dashboard.Tests/Dashboard.Tests.csproj
python -m unittest discover -s tests -p "test_*.py" -v
npm --prefix src/frontend ci
npm --prefix src/frontend run test
```

From `src/frontend`, run `npx playwright install chromium`, then `npm run test:browser` and `npm run build`. The browser tests cover desktop and mobile with synthetic API fixtures; they do not grant consent or mutate Azure resources.

The backend suite executes the package-supplied Copilot runtime against a local synthetic model provider, including images, cancellation, compaction and resume. Do not skip runtime acquisition to make the tests pass. The shared `validate.yml` workflow also builds and starts the Linux image as non-root and tests shutdown with an unavailable telemetry destination. Both deployment workflows depend on this validation job. Pushing `main` can deploy production automatically; local tests must pass first.

### Project Structure

```
src/
├── Dockerfile              # Multi-stage image: builds frontend/ and backend/ (context = src/)
├── backend/                # .NET 11 minimal API (Dashboard.csproj)
│   ├── Program.cs          # App composition, middleware, endpoint mapping
│   ├── AI/                 # Agent Framework runtime, chat SSE endpoint, tools
│   ├── Auth/               # Entra ID OAuth, session identity, token store, persistent identity
│   ├── Endpoints/          # Sessions, downloads, uploads, SEO/meta endpoints
│   ├── Feedback/           # In-app feedback form: GitHub App issue creation, content guard, rate limits
│   ├── Infrastructure/     # HTTP helper, JSON query, artifact and upload stores
│   ├── Jobs/               # Scheduled jobs: endpoints, scheduler, store, run outcomes
│   └── Observability/      # OpenTelemetry sources/meters, live-session state
└── frontend/               # Vue 3 + Vite SPA (builds into backend/wwwroot)
    ├── src/components/     # Vue components (ChatView, Dashboard, ...)
    ├── src/data/           # Prompt library and job templates
    ├── src/lib/            # Plain JS helpers (markdown, stream assembly, time formatting, ...)
    ├── social/             # Social sharing card source and upload script
    └── tests/              # Playwright desktop/mobile browser tests
infra/                      # Bicep and azd hooks (incl. scripts/setup-entra-app.ps1)
tests/                      # Backend, Python, frontend unit and live-evaluation tests
```

### Code Conventions

- **Backend**: Clean C# following Microsoft coding conventions, .NET 11 APIs, Vue 3 Composition API with `<script setup>`
- **Tools**: Return compact API JSON, use `string` parameters, and keep tools simple. Approved non-delete `PUT`/`PATCH` changes are bounded by the signed-in user's RBAC; Azure `DELETE` and mutating action `POST` operations are blocked in code.
- **Frontend**: Modern JavaScript, ECharts for visualization, SSE for streaming

See the [README](README.md) for full architecture details.

See [Minimal, Contract-Driven Architecture](docs/architecture.md) for state, transport, evidence and security boundaries.

## Reporting Issues

Please use [GitHub Issues](https://github.com/Azure-Samples/azure-finops-agent/issues) to report bugs or request features.
