# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Repository overview

EventLogMonitor is a Windows-only .NET 10 solution with three applications:

- `src/EventLogMonitor` is the production Windows Service. It subscribes to configured Windows Event Logs with `EventLogWatcher`, converts records into `EventSnapshot` objects, evaluates enabled `EventRule` filters, and dispatches email and/or HTTP webhook notifications. It does not poll or replay historical events.
- `src/EventLogMonitor.Configurator` is a Windows Forms rule-builder GUI. It edits only the `EventLogMonitor` section of the service `appsettings.json`, loads recent events for provider/ID/level selection and preview, discovers IIS pools, creates safe test events, and restores starter IIS/.NET templates. Its `Ai` subdirectory integrates optional local Ollama drafting; AI changes remain in memory until explicitly applied and saved.
- `src/EventLogMonitor.WebhookReceiver` is a small ASP.NET Core `net10.0` webhook adapter. It accepts the generic monitor webhook at `/api/sms/webhook`, validates message/phone numbers, and forwards one request per number to the configured Inforu XML SMS provider. It is a separate development/deployment component, not referenced by the Windows Service project.

The service and configurator target `net10.0-windows`; the webhook receiver targets `net10.0`. Package versions are pinned to `10.0.12`. The solution is `EventLogMonitor.sln`.

## Common commands

Run from the repository root in PowerShell or a shell with the .NET 10 SDK installed:

```powershell
dotnet restore .\EventLogMonitor.sln
dotnet build .\EventLogMonitor.sln -c Debug
dotnet build .\EventLogMonitor.sln -c Release
dotnet run --project .\src\EventLogMonitor.WebhookReceiver\EventLogMonitor.WebhookReceiver.csproj
```

There are currently no test projects or lint configuration in the repository, so `dotnet test` has no tests to execute. If a test project is added, run the whole suite with:

```powershell
dotnet test .\EventLogMonitor.sln -c Debug
```

To run one test once tests exist, use the standard .NET filter, for example:

```powershell
dotnet test .\path\to\Project.Tests.csproj --filter "FullyQualifiedName~Namespace.Class.TestName"
```

The supported packaging path is the repository script (Windows PowerShell, self-contained `win-x64` output):

```powershell
.\scripts\publish.ps1
.\scripts\open-configurator.ps1 -PublishDirectory .\publish
.\scripts\install.ps1 -PublishDirectory .\publish   # elevated PowerShell; installs and starts service
.\scripts\uninstall.ps1                              # removes service, leaves files/configuration
```

`publish.ps1` publishes both the service and configurator into the shared `publish` directory and does not overwrite an existing published `appsettings.json`. The service must be installed with administrator rights. For local development, the configurator can be started with a config path argument, and the service can be run with `dotnet run` on Windows, but actual Event Log/IIS behavior depends on permissions and installed Windows components.

## Configuration and runtime flow

The service reads `src/EventLogMonitor/appsettings.json` (or the copy beside the published executable) using the `EventLogMonitor` and `Notifications` sections. Environment variables can override nested settings using the normal double-underscore convention, e.g. `Notifications__Email__Password`.

`Program.cs` configures Windows Service hosting, Event Log diagnostics under Application/EventLogMonitor, options binding, the named `sms-webhook` HttpClient, `NotificationDispatcher`, the IIS worker-process map, and `EventLogMonitorWorker`. `EventLogMonitorWorker` compiles regex rules at startup, subscribes once per configured log, queues records through a `Channel<EventSnapshot>`, and processes them serially. Matching includes log, event ID, provider, level aliases, message substring/regex, and IIS application-pool attribution. Cooldown state is in memory and resets on restart; failed notifications are logged rather than queued for retry.

`IisWorkerProcessMap` refreshes live IIS worker-process-to-pool mappings and is used with event XML/message extraction to support pool filters. `IisApplicationPoolCatalog` is used by the configurator to enumerate IIS pools. IIS-specific attribution is best-effort: events without usable pool fields or a currently mapped process cannot satisfy a pool filter.

`NotificationDispatcher` sends plain-text SMTP mail and generic HTTP/HTTPS webhook requests. Rule channel flags must be enabled in addition to the corresponding global notification setting. Webhook body placeholders are JSON-encoded before substitution; HTTP 2xx is treated as accepted. Keep provider credentials in deployment configuration or environment variables rather than source-controlled defaults.

The configurator serializes JSON while preserving unrelated sections, so changes made by the GUI should be understood as edits to the service configuration rather than a second configuration system. `RuleTemplates.cs` supplies starter templates. The `Ai` flow is intentionally separate from service runtime: `AiSettings` is stored as `ai-settings.json` beside the configurator, `OllamaClient` talks to the configured local endpoint, and `ScenarioCatalog` maps recognized intents to known event IDs/providers before `RuleDrafter` validates and expands them. See `docs/AI-RULE-DRAFTING.md` when changing this flow.

## Operational constraints relevant to changes

- Build and test on Windows when touching Event Log, Windows Service, Windows Forms, IIS, or `System.Diagnostics.EventLog` behavior.
- Event subscriptions use `readExistingEvents: false`; a newly written event is required to exercise matching. The configurator's **Create Test Event** writes a real Windows Event Log entry and can trigger real notifications.
- The service is designed for per-machine deployment, not a central collector or dashboard. Publish output is self-contained and intended for Windows Server 2016+ / Windows 10/11 testing.
- Rule templates and AI scenario catalog entries are starting points; provider names and available channels vary by machine. Use the configurator's recent-event loading and preview against the target server before relying on a rule.
- The webhook receiver's current adapter is Inforu-specific despite the service's generic webhook contract; update its request model/options and sender together if changing provider behavior.
