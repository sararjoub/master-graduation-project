# Skills Swap

<img src="wwwroot/assests/brand-mark.svg" alt="Skills Swap logo" width="64">

**A bilingual peer-learning and skill exchange platform with verified expert sessions and AI-guided academic learning.**

Skills Swap helps people turn a learning goal into a practical next step. Members can discover a skill, find someone who teaches it, and arrange a session. They can also share skills they already know, book verified experts through Plus, or follow a structured Academic Path. Teaching is optional, and members do not need to offer a skill in return to request peer learning.

Built as a graduation project for **Orange Coding Academy**.

[Features](#features) · [Architecture](#architecture) · [Local setup](#local-setup) · [Configuration](#configuration) · [Testing](#testing) · [Project status](#project-status)

## Features

| Area | What users can do |
| --- | --- |
| **Public discovery** | Browse published categories and skills, read About and Help, compare memberships, and contact the platform through the footer. |
| **Accounts and profiles** | Register with email, confirm the account, reset a password, and build a learning profile. Google sign-in and passkeys are available when configured. |
| **Peer learning** | Pick Learn and optional Teach skills, discover partners, send requests, and coordinate a session after acceptance. Eligible participants can use private chat, share permitted PDFs, and join a Jitsi video meeting. Learners can review eligible completed sessions. |
| **Basic and Plus** | Use the Basic tier for Free-tier skills and peer learning. Active paid Plus unlocks Plus-tier skills and monthly expert credit allocations. The Pricing page shows the current monthly and annual offers. |
| **Verified experts** | Eligible Plus members can apply to teach a specific skill as a verified expert. Administrators review qualification documents. Eligible verified experts publish weekly availability, and eligible Plus learners can book an offered slot with a credit. |
| **Academic Path** | Generate and preview a structured learning plan, accept it, progress through sequential stages, and view saved-path history. |
| **Skills Swap AI Assistant** | Ask platform and learning questions in English or Arabic. The assistant can recommend published skills, explain membership, and link to the appropriate pages. Eligible members can use native Live Voice when enabled locally. |
| **Administration** | Manage the catalogue, member statuses and audit history, expert applications, future plan prices, contact messages, operations, and reports. Expert earnings and settlements are simulated. |
| **Localization** | Use English or Arabic, including RTL layouts, light and dark modes, and responsive interfaces. Scheduling uses Jordan time (`Asia/Amman`), while persisted timestamps use UTC. |

**Account model.** The application uses the **Member** and **Admin** Identity roles. Basic and Plus are membership levels. Learner and teacher describe how a member participates. Expert verification is a skill-specific approval and is separate from a Plus subscription.

### Two independent AI systems

| Feature | Provider and model | Purpose |
| --- | --- | --- |
| **Academic Path** | Local Ollama · `gemma3:4b` | Builds a preview grounded in available platform skills from the member's selected topic, level, study time, and optional goals or known skills. Accepted paths are tracked by the platform. |
| **Assistant text and Live Voice** | Google Gemini API · `gemini-3.5-flash-lite` for text and `gemini-live-1` for native audio | Answers conversational questions and guides users through the platform. The server supplies approved facts from the published catalogue and current plan data. Live Voice uses a bounded, read-only catalogue tool. |

The Academic Path generator and the Gemini assistant are configured and operated separately. The assistant can explain how to start a path, but path generation, acceptance, and progress still happen in the Academic Path interface.

## Architecture

Skills Swap is a server-rendered **ASP.NET Core MVC** application. MVC controllers accept requests and apply authorization, domain services enforce workflow rules, and **Entity Framework Core** persists data to **SQL Server**. Razor, CSS, and vanilla JavaScript handle presentation and browser interactions. Server adapters connect to Google OAuth, SMTP, Ollama, Gemini, and PayPal Sandbox. Authorized browsers join Jitsi meetings through the meeting interface.

```mermaid
flowchart LR
    B["Browser"] --> MVC["ASP.NET Core MVC and Razor"]
    MVC --> ID["ASP.NET Core Identity"]
    MVC --> S["Domain services"]
    ID --> EF["EF Core"]
    S --> EF --> DB[("SQL Server")]
    ID --> Google["Google OAuth"]
    S --> SMTP["SMTP or Development email preview"]
    S --> O["Local Ollama"]
    S --> G["Gemini text and Live API"]
    S --> P["PayPal Sandbox"]
    B --> J["Jitsi Meet"]
```

| Layer | Technologies |
| --- | --- |
| Application | C#, .NET 10, ASP.NET Core MVC, Razor |
| Data | EF Core 10, SQL Server, versioned migrations |
| Identity | ASP.NET Core Identity, email verification, Google OAuth, optional WebAuthn passkeys |
| Frontend | HTML, CSS, vanilla JavaScript, Jitsi IFrame API, WebSocket and AudioWorklet for Live Voice |
| Testing | xUnit, ASP.NET Core MVC testing tools, EF Core InMemory, opt-in SQL Server integration tests |

### Repository layout

| Location | Contents |
| --- | --- |
| [`Controllers/`](Controllers/) and [`Areas/Admin/`](Areas/Admin/) | Public, member, and administrative MVC routes |
| [`Views/`](Views/) and [`wwwroot/`](wwwroot/) | Razor pages, shared components, styles, scripts, and assets |
| [`Services/`](Services/), [`Models/`](Models/), and [`Security/`](Security/) | Business rules, view models, authorization, and provider adapters |
| [`Data/`](Data/) and [`Migrations/`](Migrations/) | EF Core model, SQL Server configuration, and migration history |
| [`docs/`](docs/) | Local configuration guides |
| [`../SkillsSwap.Tests/`](../SkillsSwap.Tests/) | Automated test project |
| [`../PROJECT_DEVELOPMENT_GUIDELINES.md`](../PROJECT_DEVELOPMENT_GUIDELINES.md) | Project development and verification guidelines |

## Local setup

### Prerequisites

- A .NET 10-compatible SDK and ASP.NET Core runtime.
- SQL Server and an account permitted to create and migrate an **isolated development database**.
- EF Core CLI 10.x, preferably the version that matches the project.
- Optional on Windows: Visual Studio with the **ASP.NET and web development** workload.
- Optional: Ollama for Academic Path, plus configured provider credentials for features you plan to use.

### 1. Clone and build

```powershell
git clone https://github.com/sararjoub/master-graduation-project.git
cd master-graduation-project/master-piece-final-visitor-flow-mvc

dotnet --list-sdks
dotnet restore SkillsSwap.sln
dotnet build SkillsSwap.sln --no-restore
```

### 2. Configure a local database

From the MVC project directory, set the Development connection string in User Secrets. The following example assumes a local SQL Server instance with Windows authentication. Replace the server with your instance name if needed.

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=localhost;Database=SkillsSwap_ReadmeDev;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=True"
```

Install the EF CLI if it is missing, then inspect and apply existing migrations **only to the isolated development database you selected**.

```powershell
dotnet tool install --global dotnet-ef --version 10.0.14
dotnet ef migrations list --project SkillsSwap.csproj
dotnet ef database update --project SkillsSwap.csproj
```

The app reads the configured database at startup and expects the schema to be in place. Normal startup initializes missing Identity roles and may initialize an administrator when explicitly configured. Keep primary and Defense Demo catalogs separate from developer and automated tests.

### 3. Start the HTTPS profile

```powershell
dotnet dev-certs https --trust
dotnet run --project SkillsSwap.csproj --launch-profile https
```

Open [https://localhost:7186](https://localhost:7186). In Visual Studio, open `SkillsSwap.sln`, select **SkillsSwap** and the **https** profile, then run. If a previous local SkillsSwap process is locking the executable or using port 7186, stop that session before rebuilding or rerunning.

## Configuration

Use **Manage User Secrets** for local credentials. For process-level overrides, replace colons in key names with double underscores. Keep secrets and real provider credentials out of source control, terminal output, and screenshots.

| Feature | Configuration | Notes |
| --- | --- | --- |
| SQL Server | `ConnectionStrings:DefaultConnection` | Use a database reserved for your development or test session. |
| Local account email | `AccountEmail:Host`, `AccountEmail:Port`, `AccountEmail:UseSsl`, `AccountEmail:UserName`, `AccountEmail:Password`, `AccountEmail:FromAddress`, `AccountEmail:PublicBaseUrl` | Configure SMTP for actual email delivery. For a controlled local Development setup, `AccountEmail:EnableDevelopmentPreview` can display generated links on the existing pages. See the [email setup guide](docs/EmailConfiguration.md). |
| Initial local admin | `AdminSeed:Email`, `AdminSeed:Password` | Optional setup for a separate local admin. Use the authorized admin sign-in route. |
| Google sign-in | `Authentication:Google:ClientId`, `Authentication:Google:ClientSecret` | Register `https://localhost:7186/signin-google` as the exact redirect URI. See the [Google setup guide](docs/GoogleSignIn.md). |
| Passkeys | `Passkeys:Enabled` | Use the configured HTTPS origin and a supported browser and device authenticator. |
| Academic Path | `AcademicPath:Enabled`, `AcademicPath:AcceptanceEnabled` | Run Ollama at `http://127.0.0.1:11434` and download the local model with `ollama pull gemma3:4b`. |
| Gemini text | `Gemini:ApiKey`, `Gemini:FreeTierConfirmed` | Set the free-tier confirmation only after verifying eligibility for the configured Google project. Keys are held server-side. |
| Gemini Live Voice | `GeminiLive:Enabled`, `GeminiLive:DailySessionLimit` | Uses the existing Gemini key. Available through the eligible local Development workflow with microphone consent and the existing session limits. |
| PayPal Sandbox | `Payments:PayPalSandbox:Enabled`, `Payments:PayPalSandbox:ClientId`, `Payments:PayPalSandbox:ClientSecret`, `Payments:PayPalSandbox:MerchantId` | Use a Sandbox merchant and Sandbox payment details. With PayPal enabled, legacy simulation is blocked. When PayPal is explicitly disabled, `Payments:EnableSimulation` can enable the fallback where supported. |
| Meetings and documents | `VideoMeeting:Enabled`, `ChatPdf:AllowDevelopmentUpload`, `ExpertDocuments:AllowTrustedLocalUpload` | Jitsi needs network and browser media permissions. Trusted-local document allowances are intended for controlled local environments. |

## Try the main workflows

| Journey | Where to start |
| --- | --- |
| **Explore as a visitor** | [Home](https://localhost:7186/) → [Browse Skills](https://localhost:7186/categories) → choose a published skill and open its details. |
| **Learn with a peer** | [Sign up](https://localhost:7186/signup) → verify email → complete your profile → [Find Partners](https://localhost:7186/skill-partners) → send a request. When accepted, arrange the session and use its private chat or meeting entry. |
| **Learn with an expert** | [Pricing](https://localhost:7186/pricing) → confirm Plus access and credits in [My Subscription](https://localhost:7186/subscription) → find a verified expert → choose an eligible time. Use Sandbox test data at checkout. |
| **Teach as a verified expert** | Add a Teach skill → open the [expert application](https://localhost:7186/apply-expert) → submit qualifications for review. Once approved and eligible, manage availability in the [expert workspace](https://localhost:7186/expert-workspace). |
| **Follow an Academic Path** | Open [Academic Path Setup](https://localhost:7186/career-path-setup) → enter preferences → generate and review a preview → accept the plan and track progress. |
| **Ask the assistant** | Open the robot on an eligible public or member page. Ask for a skill, a platform explanation, or guidance about your next step. |
| **Contact or administer** | Open [Contact Us](https://localhost:7186/contact) through the shared footer. Authorized administrators can sign in at [Admin Login](https://localhost:7186/Admin/admin-html/admin-login) and open the Contact Messages inbox. |

## Testing

Tests cover account workflows, authorization, published skill discovery, peer scheduling, expert eligibility and booking, membership, payment processing, and grounded assistant behavior. Run focused suites from the MVC project folder.

```powershell
dotnet test ../SkillsSwap.Tests/SkillsSwap.Tests.csproj --filter "FullyQualifiedName~ChatbotPlatformKnowledgeTests|FullyQualifiedName~ProfileSetupValidationTests|FullyQualifiedName~RouteProtectionTests"
```

The assistant suite uses test data and mocked Gemini responses. For SQL Server integration tests, review the fixture's opt-in settings and database target first. Use disposable records, local email capture and Sandbox providers. Actual SMTP delivery, device passkeys, Jitsi media and real-time Gemini audio need their own configured verification.

## Security and project status

- Account and administrative operations use Identity and server-side authorization. Protected resources apply role, ownership or participation checks. State-changing forms use antiforgery protection where applicable.
- Subscription fulfillment validates payment on the server. PayPal uses **Sandbox**. Additional expert sessions remain a planned purchase option, and expert settlements are simulated.
- The assistant is read-only. It uses approved platform facts and validated navigation links. Users should avoid entering passwords, private messages, payment details, or other sensitive content.
- Production readiness depends on deployment-specific work such as secret management, monitoring and backup recovery, actual malware scanning for uploads, and provider verification. Defense Demo is a separate local profile with a separate database and is outside the normal setup above.

## Design reference

The [Skills Swap Figma design](https://www.figma.com/design/JYHU8VnkKdfMe62bl6MhxT/Skills-Swap-%C2%B7-Complete-Individual-User-Flow?node-id=0-1&t=xeU2gOqMuB3bXGL7-1) documents the original interaction design. The MVC project is the working implementation.

## Project Documentation & Presentation

- [Graduation Project Documentation (Word)](./Documentation/Skills_Swap_Graduation_Project_Documentation_Final_Updated.docx)

- [Graduation Project Presentation (PowerPoint)](./Documentation/Skills_Swap_Graduation_Presentation_Canvas.pptx)
