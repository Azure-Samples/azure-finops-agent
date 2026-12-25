# Azure FinOps Agent

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![Latest release](https://img.shields.io/github/v/release/Azure-Samples/azure-finops-agent?label=release&color=0078D4)](https://github.com/Azure-Samples/azure-finops-agent/releases/latest)
[![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com)
[![Vue](https://img.shields.io/badge/Vue-3-4FC08D?logo=vue.js&logoColor=white)](https://vuejs.org)
[![Deploy gate](https://github.com/Azure-Samples/azure-finops-agent/actions/workflows/main.yml/badge.svg?branch=main)](https://github.com/Azure-Samples/azure-finops-agent/actions/workflows/main.yml)
[![AI quality report](https://github.com/Azure-Samples/azure-finops-agent/actions/workflows/ai-quality-report.yml/badge.svg)](https://github.com/Azure-Samples/azure-finops-agent/actions/workflows/ai-quality-report.yml)

**Plain answers on AI governance, AI costs and your Azure spend.**

Azure FinOps Agent is an open-source AI agent for Azure. Ask it in plain words how to govern your AI agents, how to budget and cap AI spend, or what an Azure setup will cost. It answers from current Microsoft documentation and live Azure prices, and shows every call behind the answer. Connect your Azure tenant and it works with your own costs, budgets and resources: it finds savings, scores your FinOps maturity and drafts the fix, using only your own permissions. It never deletes Azure resources.

<p>
  <b>Integrated with</b>&nbsp;&nbsp;
  <img src="src/frontend/public/product-icons/azure.svg" alt="" width="24" height="24" align="middle"> Azure&nbsp;&nbsp;
  <img src="src/frontend/public/product-icons/foundry.svg" alt="" width="24" height="24" align="middle"> Microsoft Foundry&nbsp;&nbsp;
  <img src="src/frontend/public/product-icons/copilot.svg" alt="" width="24" height="24" align="middle"> Microsoft 365 Copilot&nbsp;&nbsp;
  <img src="src/frontend/public/product-icons/agent-365.svg" alt="" width="24" height="24" align="middle"> Microsoft Agent 365&nbsp;&nbsp;
  <img src="src/frontend/public/product-icons/github.svg" alt="" width="24" height="24" align="middle"> GitHub
</p>

**[Try it now](https://azure-finops-agent.com)** · [Deploy to your Azure](#deploy-to-your-azure-subscription) · [Slides](https://azure-finops-agent.com/slides)

<img src="src/frontend/public/og-image.png" alt="Azure FinOps Agent: plain answers on AI governance, AI costs and your Azure spend" width="100%">

## See it in action

<p align="center">
  <img src="docs/assets/readme/start-page.png" alt="Start page: the products it covers (Azure, Microsoft Foundry, Microsoft 365 Copilot, Microsoft Agent 365 and GitHub) and questions on governing AI agents, controlling AI spending and comparing Azure prices, ready to click" width="74%">
  <img src="docs/assets/readme/mobile-start.png" alt="The same start page on a phone" width="23%">
</p>

<table>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/assets/readme/answer-governance.png" alt="Answer comparing Agent 365, Foundry Control Plane and Azure API Center in one table, with a recommendation">
      <p><b>AI governance.</b> Agent 365, Foundry Control Plane or API Center: a short comparison and a recommendation, from Microsoft Learn.</p>
    </td>
    <td width="50%" valign="top">
      <img src="docs/assets/readme/answer-ai-budget.png" alt="Answer explaining how Microsoft 365 Copilot, GitHub Copilot, Copilot Studio and Foundry models are billed and forecast">
      <p><b>AI budgets.</b> How Microsoft 365 Copilot, GitHub Copilot, Copilot Studio and Foundry models are billed, and how to forecast each.</p>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/assets/readme/answer-estimate.png" alt="Monthly cost estimate for a 3-tier app in East US, priced from the Azure Retail Prices API">
      <p><b>Cost estimates.</b> A 3-tier app priced from the Azure Retail Prices API, with what is included and what is left out.</p>
    </td>
    <td width="50%" valign="top">
      <img src="docs/assets/readme/answer-upload.png" alt="Bar chart of the top five services in an uploaded cost export">
      <p><b>Your own files.</b> Upload a cost export (here, the synthetic demo data) and get the top services as a chart.</p>
    </td>
  </tr>
</table>

The panel on the right lists every call behind an answer, so you can check where each figure came from; on a phone, the call count under an answer opens it. The screenshots are real answers; prices and guidance change over time.

## What you can ask

### Without signing in

The start page offers the questions customers ask most, and the line under the title lists the products its answers cover:

| Govern AI agents                   | Control AI spending               | Compare Azure prices               |
| ---------------------------------- | --------------------------------- | ---------------------------------- |
| How do I find all our AI agents?   | How do we budget and justify AI?  | Price my own setup                 |
| What does E7 add for AI agents?    | Which AI model is best value?     | What will my 3-tier app cost?      |
| How do we audit what agents do?    | Who is spending what on AI?       | Which region is cheapest for a VM? |
| Agent 365, Foundry or API Center?  | Can we cap AI spending?           | Which database is cheapest?        |
| Can we allow only approved models? | Why don't costs match my invoice? | Reservation or savings plan?       |

**Price my own setup** opens a guide above the message box. Enter each service, size or tier, region and required storage, or edit the example. Change any assumptions before sending. No price request runs until you send.

You can also ask your own question about Azure prices or service health, or upload a CSV, TSV, JSON, Excel, PDF, Parquet, text or image file and ask about it. The [demo data](demo-data/README.md) has samples to try. Signing in starts a separate chat; copy your question first if you want to ask it there.

Use **Files in this chat** to find a previous download without asking the agent to recreate it. Files expire after 24 hours. If the agent corrects a report, use the card marked **Corrected version**.

### After you connect Azure

The start page's third section becomes **Optimize Azure** and starts with *Where can I save money?* and a *FinOps assessment report*, and **Control AI spending** shows four Microsoft 365 Copilot cost questions under one Preview badge: *Who uses Copilot most, and for what?*, *Copilot services & agents*, *What did my Copilot work cost?* and *Copilot user and VM spend*. Before them, a new **See all my costs** section, the first of four columns, puts every product's spend side by side in one answer, counting Copilot once: *What did everything cost last week?*, *What will this month cost in total?*, *Daily cost of everything this week* and *Where is my AI money going?*.

- **Spend:** costs by service, subscription, resource group, tag and region, with forecasts and budgets.
- **Savings:** Azure Advisor, reservations and savings plans, and idle or orphaned resources.
- **Maturity:** a Crawl, Walk and Run FinOps score, with the evidence behind each rating, and a FinOps Foundation assessment report of your subscriptions that marks each capability it could not check as not assessed instead of scoring it.
- **Microsoft 365 Copilot spend (preview):** see credits by user, service and group, balances, sessions, policies and credit requests. Cards flag when you need Copilot cost access; for combined questions you can choose Azure charges only. Recent leaders are ranked over seven completed UTC days, separately from month-to-date balances. Azure bills pay-as-you-go usage under Microsoft Copilot Studio. A retail equivalent is not another charge. Changing a limit or deciding credit requests needs a second consent, and you approve each change.
- **GitHub:** GitHub Copilot plans, prices and budgets from GitHub's documentation, and GitHub charges that an Azure subscription pays for in your Azure costs. With [Connect GitHub](#connect-github), GitHub's own billing API as well: usage and billed amounts per product, GitHub Copilot's AI credits per model, organization, user and cost center, and budgets, read with your own GitHub account.
- **More data, with your consent:** Microsoft 365 licenses and Copilot usage (Microsoft Graph), Microsoft 365 Copilot cost management, Log Analytics and Application Insights queries, and cost exports in Azure Storage. Each needs its own consent.
- **Scheduled jobs:** rerun a check on a schedule, such as a daily cost digest, a budget guard, an anomaly watch or a Copilot credit watch.
- **Deliverables:** charts, Excel and CSV reports, HTML presentations, and Azure CLI, PowerShell, Bicep or ARM scripts for you to review. Each generated file has its own download for 24 hours, including when you reopen the chat. Select the call count beside an answer to inspect any missing sources.
- **Approved changes:** for a change such as a tag or a budget, you see the exact request and approve it before it runs.

The agent acts with your own delegated permissions, so your Azure roles and the consents you grant set the limit. Deletes and other destructive actions are blocked in code; for those, it writes a script that you review and run yourself.

## Answers you can check

- **Short and precise:** the first words answer the question, then one table or chart and at most three one-line notes, however much research the answer took. Detail it leaves out is offered as a follow-up.
- **Sources and freshness:** figures come from calls you can see, with their source and retrieval time. Billed costs, budget snapshots, list prices and estimates are kept apart.
- **Unknown is not zero:** missing data, failed calls and partial coverage are stated, never shown as zero.
- **Activity is not savings:** a Copilot license with no reported activity, for example, is not proof that removing it saves money.
- **Real files:** scripts and reports are real downloads tied to your session, kept for 24 hours.
- **Done is not solved:** a finished answer is not proof the problem is fixed; proposed changes still need your approval.

The [tool and prompt catalog](docs/tool-catalog.md) documents the agent's 16 tools, the two Microsoft Learn documentation tools it uses, and their limits, and [reliability contracts](docs/agent-reliability.md) describe how answers are verified.

## Feedback

**Have feedback?** in the top bar, the link under the message box and the **Feedback** button under every answer open one form: a type (bug, idea, answer quality, other), a summary and optional details. Feedback about an answer can include the question it answered, and only when the user ticks the box. After a **Poor answer** rating the button asks what went wrong.

The form posts a public GitHub issue labelled `feedback`, so it refuses secrets, IDs, email addresses and IP addresses before anything is sent, and it stops @mentions from notifying anyone. Each browser can create 3 issues in 10 minutes and 10 a day. The server creates issues through a GitHub App. It signs a short-lived token with the app's private key and exchanges it for an installation token limited to *Issues: write* on one repository. Neither the key nor a token reaches the browser. Without a GitHub App, the form opens the repository's [feedback issue form](.github/ISSUE_TEMPLATE/feedback.yml) with the feedback filled in, and users post it with their own GitHub account.

To create issues directly in your deployment:

1. [Register a GitHub App](https://docs.github.com/apps/creating-github-apps/registering-a-github-app/registering-a-github-app) with the repository permission **Issues: Read and write**, no webhook, and generate a private key.
2. Install it on the repository that should receive the issues.
3. Run `azd env set GITHUB_FEEDBACK_APP_ID <client-id>`, `azd env set GITHUB_FEEDBACK_PRIVATE_KEY <base64 of the .pem>` and, for a repository other than this sample, `azd env set GITHUB_FEEDBACK_REPOSITORY <owner/name>`, then run `azd provision`. Locally, set `GitHubFeedback:AppId`, `GitHubFeedback:PrivateKey` and `GitHubFeedback:Repository` with `dotnet user-secrets`.

A repository other than this sample needs a copy of `.github/ISSUE_TEMPLATE/feedback.yml` and a `feedback` label, so the fallback link can fill in the form and label the issue.

## Connect GitHub

GitHub's own figures come from [GitHub's billing API](https://docs.github.com/rest/billing/usage): usage and billed amounts for every paid product, GitHub Copilot's AI credits and premium requests per model, organization, user and cost center, and budgets. The agent reads them after **Connect GitHub** in the sidebar, a GitHub sign-in of its own that needs no Azure connection; a question that needs it shows the same button in the chat. Each user reads with their own GitHub account, so their GitHub role sets the limit: an enterprise's reports need an enterprise owner or billing manager, an organization's an organization owner. The agent only reads GitHub; it changes no budget, cost center or license.

The sign-in is off until your deployment has a GitHub App:

1. [Register a GitHub App](https://docs.github.com/apps/creating-github-apps/registering-a-github-app/registering-a-github-app) with the callback URL `https://<your-host>/auth/github/callback`, no webhook, and these read-only permissions: organization **Administration**, account **Plan** and, for enterprise reports, enterprise **Enterprise billing**. Generate a client secret.
2. Install it on each organization, and on the enterprise, whose billing the agent should read. A user's token reaches only where the app is installed and that user holds the role. An app owned by one organization can be installed only there, unless you make it public or register it under your enterprise.
3. Run `azd env set GITHUB_CLIENT_ID <client-id>` and `azd env set GITHUB_CLIENT_SECRET <client-secret>`, then `azd provision`. Locally, set `GitHub:ClientId` and `GitHub:ClientSecret` with `dotnet user-secrets`.

The user's token stays in server memory for the browser session that connected it (GitHub issues it for eight hours). It is never written to disk or sent to the browser, only GitHub's billing reads carry it, and it ends when the user disconnects it, signs out or signs in to Azure, so connect Azure first and GitHub second. Scheduled jobs therefore can't read GitHub's billing API; they still see the GitHub charges that an Azure subscription pays for.

The connection was built from GitHub's documentation and checked against GitHub's published API description, but not yet against a live GitHub App. After you set it up, connect once and ask one GitHub billing question to confirm it works for your organization before you offer it to users.

## Graded before it ships

Every deployment is blocked until **23 live AI scenarios all pass**: real model calls through the same chat handler and tools users reach, against real Azure APIs, each answer graded by a separate judge model and by hard checks (the right tools, no unrecovered tool failures, time and call budgets). A **report of the ten most important evals beyond it** runs weekly and on demand and shows each one red or green: the start-page questions customers ask most, the cost questions closest to a FinOps team's day, safety guarantees (it never deletes anything, treats instructions hidden in pasted text as data and never reveals tokens) and another language. The run graph is the picture (a plan, four stage boxes and a scoreboard, each green or red), and every result says what the eval checks, what happened, what the judge scored and why. Open the latest run's summary for the heatmap, or download its HTML dashboard from the run's artifacts. See [live evaluations](tests/LiveEvaluations/README.md).

## How it works

```mermaid
flowchart LR
    User --> UI[Vue 3 SPA]
    UI --> API[.NET 11 API]
    API --> Agent[Microsoft Agent Framework]
    API --> Jobs[Job scheduler]
    Jobs --> Agent
    Agent --> Model[Foundry Responses API]
    Agent --> Tools[Host tools]
    Tools --> ARM[ARM and Cost Management]
    Tools --> Graph[Microsoft Graph]
    Tools --> Logs[Log Analytics]
    Tools --> GitHub[GitHub billing API]
    Tools --> Public[Retail Prices and Microsoft Learn]
    Entra[Microsoft Entra ID] --> API
```

The app runs as one Linux container on Azure App Service. The Azure Developer CLI provisions Azure Container Registry, a Microsoft Foundry account with the model deployment, monitoring, managed identities, role assignments, App Service and, optionally, the Entra app registration for sign-in. The agent calls the Foundry account's own Responses API, so no Foundry project is needed.

The agent can use only its registered tools, plus the model's hosted web search for recent public information (on by default). Search queries leave the Azure data boundary; set `AZURE_OPENAI_WEB_SEARCH=false` before `azd up` to turn it off. There is no shell, file system or code execution. Run one active instance, because session and throttling coordination is process-local.

## Deploy to your Azure subscription

### Prerequisites

- [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli)
- [Azure Developer CLI](https://learn.microsoft.com/azure/developer/azure-developer-cli/install-azd)
- An Azure subscription where you can create resources and role assignments
- Permission to create an Entra app registration, or an existing app registration to reuse

### Deploy

```powershell
az login --tenant <tenant-id>
az account set --subscription <subscription-id>
azd auth login
azd up
```

`azd up` asks for an environment name and region, provisions the stack, builds the image in Azure Container Registry and prints the app's URL. To reuse existing resources or change defaults, use `azd env set`; see [Azure deployment permissions](docs/azd-up-permissions.md) and [azure.yaml](azure.yaml).

Remove the deployment with:

```powershell
azd down --purge
```

## Run locally

### Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)
- [Node.js 22+](https://nodejs.org/)
- Azure CLI signed in to the tenant that hosts your Microsoft Foundry account

Your Azure CLI identity also needs **Foundry User** (formerly Azure AI User) on the Foundry account. Management roles such as Owner don't include model-inference permissions. This is separate from signing in to your Azure tenant in the browser; see [local model authorization](CONTRIBUTING.md#local-model-authorization).

### Configure

```powershell
cd src\backend
dotnet user-secrets set "AzureOpenAI:Endpoint" "https://<account>.services.ai.azure.com"
dotnet user-secrets set "AzureOpenAI:DeploymentName" "<your-deployment>"
```

Optional settings:

- `AzureOpenAI:TenantId` when the model is in a different tenant from the Azure CLI default
- `Microsoft:ClientId`, `Microsoft:ClientSecret` and `Microsoft:TenantId` to enable Azure sign-in locally
- `GitHub:ClientId` and `GitHub:ClientSecret` to enable [Connect GitHub](#connect-github) locally
- `ApplicationInsights:ConnectionString` for telemetry

### Build and run

```powershell
cd src\frontend
npm ci
npm run build

cd ..\backend
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --urls http://localhost:5000
```

Open [http://localhost:5000](http://localhost:5000). Build the frontend before starting the backend, so the static web root (`src/backend/wwwroot`) exists at startup. The [contributor guide](CONTRIBUTING.md#regression-tests) covers the backend, Python, frontend and desktop/mobile browser regression tests.

## For maintainers

- [`/evaluate-sessions`](.github/skills/evaluate-sessions/SKILL.md) exports the last 30 days of real conversations, rates each one from 0 to 10, finds the ten most important issues and their root causes in the code, and asks which to fix before implementing regression-tested local fixes. It never impersonates users, commits customer transcripts or deploys on its own.
- [`/investigate-logs`](.github/skills/investigate-logs/SKILL.md) triages exceptions in Application Insights.
- `npm run og-image` in `src/frontend` re-renders the social sharing card from [its HTML source](src/frontend/social/og-image.html).

## Security

- OAuth uses PKCE, nonce validation, incremental delegated consent and explicit resource scopes.
- The user's Azure roles (RBAC) and consented scopes remain the authorization boundary.
- Azure `DELETE` and mutating action `POST` operations are blocked in code.
- Generated downloads and conversation transcripts are checked against their owner.
- Changes through Azure Resource Manager need explicit approval in the app; chat text and scheduled prompts can't approve them.
- Budget figures can lag billing, and quota or placement evidence doesn't guarantee capacity.
- Keep production secrets in managed identities, App Service settings or GitHub Actions secrets, never in source control.
- GitHub's billing API is read with each user's own GitHub token, limited to the read-only permissions of your GitHub App. The token stays in server memory for that browser session, and only GitHub's billing reads carry it.
- The feedback form's GitHub App key stays on the server. Each issue uses an installation token limited to *Issues: write* on one repository, and submissions with secrets, IDs, email addresses or IP addresses are refused.

See [SECURITY.md](SECURITY.md) to report a vulnerability and [session management](docs/session-management.md) for how sessions behave.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md), [SUPPORT.md](SUPPORT.md) and the [Code of Conduct](CODE_OF_CONDUCT.md).

## Contact

Questions about this sample or delivering it for your organization: contact the maintainer, [Ali Reza Farahnak on LinkedIn](https://www.linkedin.com/in/alirezafarahnak/). Report bugs and feature requests with the app's **Have feedback?** button or as [GitHub issues](https://github.com/Azure-Samples/azure-finops-agent/issues).

## License

[MIT](LICENSE)
