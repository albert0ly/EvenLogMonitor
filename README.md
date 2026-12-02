# Windows Event Log Monitor

A small .NET 10 Windows Service that watches local Windows Event Logs and sends notifications when an event matches a configured rule. It is intended for a small number of Windows servers and does not require a central monitoring server, database, Docker, or Linux.

**ZIP contents:** source code and PowerShell build/install scripts (not precompiled EXEs). Run `scripts\publish.ps1` on a Windows build computer with the .NET 10 SDK to produce a self-contained deployment package containing the service, rule-builder GUI, and IIS webhook receiver.

## What it does

- Subscribes to new events in the configured Windows Event Logs (no periodic polling).
- Filters by log name, Event ID, provider/source, level, message text, and (where event data permits) IIS application pool.
- Sends plain-text email through SMTP or a Microsoft Graph email webhook.
- Can call an HTTP/HTTPS SMS-provider webhook with a configurable JSON body and headers.
- Supports per-rule cooldowns to reduce repeated notifications.
- Writes structured diagnostics with configurable levels to rolling text log files for the service, configurator, and webhook receiver.
- Writes service diagnostics to the Windows Application Event Log, source `EventLogMonitor`, when enabled.
- Starts automatically with Windows when installed as a service.

Each server runs its own copy. For 2–10 servers, install it on each machine and use the same notification configuration. Notifications identify the originating computer. This version does not provide a central dashboard or central event collector.

## Requirements

- Windows Server 2016 or later (or Windows 10/11 for testing).
- .NET 10 SDK to build/publish. The published output is self-contained, so the target machine does not need the .NET runtime installed.
- Administrator rights to install the service.

## Configure

Edit `src\EventLogMonitor\appsettings.json` before publishing, or edit `appsettings.json` in the published folder after publishing. Logging is configured under `Logging`; the default text log path is `C:\ProgramData\EventLogMonitor\Logs\` and can be changed per application.

### Logs to watch

```json
"Logs": [ "Application", "System", "Security", "MyCompany-Product/Operational" ]
```

Use actual channel names from Event Viewer. The service subscribes only to the logs listed here. It handles new events written after the service starts; it does not replay historical events.

### Event rules

Example:

```json
{
  "Name": "Failed logons",
  "Enabled": true,
  "LogName": "Security",
  "EventIds": [ 4625 ],
  "Providers": [ "Microsoft-Windows-Security-Auditing" ],
  "Levels": [],
  "MessageContains": "administrator",
  "MessageRegex": "",
  "ApplicationPools": [],
  "CooldownSeconds": 300,
  "NotifyEmail": true,
  "NotifySms": true
}
```

- `LogName`: exact log name, or `*` for any log listed under `Logs`.
- `EventIds`: empty means any Event ID.
- `Providers`: exact provider/source names; empty means any provider.
- `Levels`: accepted names are `Critical`, `Error`, `Warning`, `Information` (also `Informational` or `Info`), and `Verbose` (also `Debug`). Empty means any level.
- `MessageContains`: simple case-insensitive substring match against the rendered event message. Empty means any message.
- `MessageRegex`: optional advanced .NET regular expression matched against the rendered event message. Empty means any message.
- `ApplicationPools`: optional IIS pool names. Empty means no pool filter. Pool attribution uses event XML fields, explicit message references, and event process ID matched to IIS worker processes where available; not every event can be attributed to a pool.
- `CooldownSeconds`: suppresses further notifications for that rule after a successful notification. `0` disables cooldown.
- `NotifyEmail` / `NotifySms`: select the channel(s) for that rule. Both default to `true` when omitted; set either to `false` to disable it for that rule. Each channel must also be enabled in `Notifications`.

The sample configuration includes IIS/.NET-focused rules. A generic non-IIS application-crash rule and the Security failed-logon rule are disabled by default. The ASP.NET Core Module rule is provider-based and may need adjusting to match the provider name on your server.

### Email

The `Notifications:Email` (SMTP) and `Notifications:MailWebhook` sections are independent. A rule must have `NotifyEmail` enabled to use either. If both sections are enabled, both send an email; delivery is attempted separately even if one fails.

#### SMTP

Set `Notifications:Email:Enabled` to `true` and configure:

- `SmtpHost`, `SmtpPort`
- `EnableSsl` (STARTTLS; this setting is not implicit TLS for port 465)
- `UserName`, `Password` (leave `UserName` empty for an unauthenticated relay)
- `From`, `To`

The app uses SMTP username/password authentication when `UserName` is supplied. Some mail providers disable SMTP password authentication; use a permitted SMTP relay or provider-specific app password where applicable.

Avoid storing real credentials in source control. You can override the password using a machine environment variable before starting the service:

```powershell
[Environment]::SetEnvironmentVariable('Notifications__Email__Password', 'YOUR_PASSWORD', 'Machine')
```

Restart the service after changing machine environment variables.

For local development, each project can use its own untracked
`appsettings.Development.json` for sensitive settings. The monitor loads it
when `DOTNET_ENVIRONMENT` is `Development`; the monitor and webhook receiver
development launch profiles set their environments to `Development`. These files are copied
to build output but excluded from publish output. Use environment variables
or a secure secret store for deployed services.

#### Microsoft Graph mail webhook

The deployment package includes `EventLogMonitor.WebhookReceiver`, which the setup script hosts separately in IIS. Configure the monitor:

```json
"MailWebhook": {
  "Enabled": true,
  "To": [ "admin@example.com" ],
  "Url": "https://localhost:7166/api/email/simplesend",
  "Headers": {}
}
```

In the receiver, configure `Graph:TenantId`, `Graph:ClientId`, `Graph:ClientSecret`, and `Graph:MailboxAddress`. Register an application in Microsoft Entra ID, grant the Microsoft Graph **application** permission `Mail.Send` with administrator consent, and scope the application's mailbox access as appropriate. For local development, merge the following section into the receiver's ignored `appsettings.Development.json`:

```json
"Graph": {
  "TenantId": "<tenant-id>",
  "ClientId": "<application-client-id>",
  "ClientSecret": "<client-secret>",
  "MailboxAddress": "<sender-mailbox>"
}
```

In production use environment variables such as `Graph__ClientSecret` or a secure secret store. Never commit credentials.

The receiver exposes `POST /api/email/simplesend`, compatible with EmailSender's multipart fields `To`, `Cc`, `Bcc`, `Subject`, `Body`, `IsHtml`, and `Attachments`. Repeat recipient and attachment fields for multiple values. `To` and `Subject` are required; `IsHtml` defaults to `true`. Attachments are limited to 3 MiB each and 10 MiB per entire request; large-attachment upload is not supported. The monitor itself sends plain text without attachments. Graph is called with `saveToSentItems: false`, so it does not save a Sent Items copy. A `202 Accepted` response means Graph accepted the request, not that delivery is guaranteed. Failed notifications are logged and are not queued for retry.

**The receiver does not authenticate callers.** Run it only on a trusted network and protect it with a firewall and an authenticated HTTPS reverse proxy before exposing it; the monitor's optional `Notifications:MailWebhook:Headers` can supply headers required by that proxy. Do not send credentials over untrusted HTTP. The development launch profile provides local HTTPS; trust the development certificate when needed. See `src\EventLogMonitor.WebhookReceiver\EventLogMonitor.WebhookReceiver.http` for sample requests.

### SMS webhook

SMS providers have different API URLs, authentication methods, and request bodies. This project therefore uses a generic HTTP webhook rather than claiming compatibility with every SMS provider.

Set `Notifications:SmsWebhook:Enabled` to `true`, then configure `Url`, optional `Headers`, `Method`, and `BodyTemplate`. The body template is sent as the request body. Placeholders are replaced with JSON-encoded values:

- `{{message}}`, `{{subject}}`, `{{machine}}`, `{{log}}`
- `{{eventId}}` (number)
- `{{provider}}`, `{{time}}`, `{{rule}}`

For example, a provider expecting `to` and `message` fields could use:

```json
"BodyTemplate": "{\"to\":\"+972501234567\",\"message\":{{message}}}"
```

Add the authentication header required by your SMS provider in `Headers`. Check the provider's API documentation for the exact URL, body format, and authentication. An HTTP 2xx response means the webhook accepted the request; it does not guarantee final SMS delivery. Provider charges may apply.

## Build and install

1. Install the .NET 10 SDK on a Windows x64 build machine. From the project folder run:

```powershell
.\scripts\publish.ps1
```

If the execution policy blocks local scripts, run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\publish.ps1` after reviewing the script.

The script publishes all three applications into `publish`. On its first run it creates an ignored `setup_config.json` in the repository root using the monitor and receiver's base settings overlaid by their local `appsettings.Development.json` files, and copies it into the package. Existing `setup_config.json` is reused, not overwritten. If a development file is missing, review and fill in the missing values yourself. `setup_config.sample.json` contains examples and placeholders only.

Publishing deletes and recreates the entire `publish` directory, including any configuration changes made inside it. The separate root `setup_config.json` is reused and copied into the new package.

2. Copy the complete `publish` folder securely to the test computer, for example to `C:\EventLogMonitor`. Protect the copy: **`setup_config.json` contains plaintext secrets** and file permissions may not survive copying. The published output is self-contained, so it does not require the SDK on the target.

3. Edit `C:\EventLogMonitor\setup_config.json` on the test computer. Review the phone numbers, email recipients, SMTP settings, Inforu credentials and Graph credentials. Disable any notification channel you do not want to use. The receiver's Inforu and Graph settings are independent; both sets of credentials are needed when both channels are enabled. Graph also requires an Entra application with the appropriate `Mail.Send` application permission and administrator consent.

4. On the test computer, double-click `setup.cmd` in the package folder and approve the Windows administrator prompt. It opens an elevated PowerShell window and runs setup. Alternatively, open PowerShell **as Administrator** and run:

```powershell
cd C:\EventLogMonitor
.\setup.ps1
```

If the local PowerShell execution policy blocks local scripts, use a process-scoped policy after reviewing them: `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\setup.ps1`.

The script checks IIS and the .NET 10 ASP.NET Core runtime/IIS module, asks before installing missing prerequisites, and may require a restart and another run. Automatic Hosting Bundle installation uses `winget`; without it, install the .NET 10 Hosting Bundle manually after IIS. It asks whether to create a dedicated IIS site on `127.0.0.1:5161` or use an existing site. If there is one existing site, it selects it automatically; otherwise it lists the sites for selection. It creates a new application under the selected site without deleting or modifying existing applications or site bindings.

For an existing site, setup lists its HTTP and HTTPS bindings and asks which to use when more than one exists. It builds both webhook URLs from the chosen protocol, port, host name and application path. A wildcard HTTP binding without a host name uses `127.0.0.1`; an HTTPS binding without a host name prompts for a certificate-matching local host name or IP. HTTPS requires a valid certificate trusted by both the installer and the monitor's service account. Setup checks that the chosen host resolves only to local IPv4 addresses covered by the binding; IPv6-only or mixed IPv4/IPv6 DNS results are not supported. DNS must remain local after installation.

Setup adds an IIS IP restriction to the receiver application allowing this computer's IPv4 addresses, and asks to install IIS IP and Domain Restrictions if needed. If IIS locks this configuration section, an administrator must permit it for the receiver application; setup will fail its health check rather than removing the restriction. On a shared site this restriction does not authenticate callers, and local addresses can be affected by proxies or network configuration. Use appropriate firewall and proxy controls.

The receiver has no authentication. Local-address restrictions do not prevent other local users from calling it; a local reverse proxy could also forward remote requests to it. Do not expose the receiver through a proxy or externally without adding authentication and HTTPS. The installer restricts access to the setup and application configuration files to the installing account, local administrators, SYSTEM, and, for the receiver configuration, its IIS application pool identity. The secrets are **not encrypted**. Run the configurator with an account that can access the monitor configuration.

The script verifies the receiver responds, then installs and starts the `EventLogMonitor` service as LocalSystem. It asks separately whether to install Ollama and pull the configured Qwen model. That download is several gigabytes and needs internet access and `winget` if Ollama is not installed. Ollama is user-scoped on Windows: start it for the user running the configurator. For a remote AI endpoint, install the model on the remote host separately. The configurator itself runs manually. Setup stops rather than replacing an existing service, site, application or application pool. If setup fails after creating IIS resources, inspect and remove only the resources created by that attempt before retrying.

Use the configurator to adjust rules for the test computer, save, then restart the service. LocalSystem normally has permission to read the local Security log. If you change the service account, grant it read access to every monitored log; Security log access needs particular care.

To remove the monitor service from the package directory:

```powershell
.\scripts\uninstall.ps1
```

Uninstalling removes the Windows service but leaves the IIS site/application, application pool, published files and configuration in place.

## Service management

```powershell
Get-Service EventLogMonitor
Start-Service EventLogMonitor
Stop-Service EventLogMonitor
Restart-Service EventLogMonitor
```

Service diagnostics appear in Event Viewer under **Windows Logs → Application**, source `EventLogMonitor`.

## Test safely

Start by configuring one harmless test rule for an event you can generate in a non-production environment. In the configurator, select an enabled rule, save the rule and configuration, restart the monitor, then click **Create Test Event** under Notification rules. It attempts a real Windows Event Log write using the rule's first provider (or `EventLogMonitor.Test` if no provider is selected), a supported Event ID and level, and a deterministic message containing the required phrase/pool name. The final message line is `For test purposes. Not real event`. There is no per-click confirmation; the write can trigger real email/SMS notifications and provider charges.

Windows classic Event Log writes may reject a protected provider, a source registered to another log, a restricted channel, or unsupported levels/IDs. A new source registration may require Administrator rights and a second click after Windows activates it. A rule with an incompatible regex cannot be generated automatically. The configurator reports rejection or a mismatch instead of claiming delivery. For unsupported provider rules, create a separate enabled Application-log rule for source `EventLogMonitor.Test`, save the configuration, restart the monitor, and test that companion rule. This tests notification delivery, not the original provider filter.

The monitor must already be running and watching the log when the event is written; it does not replay past events. Cooldown and disabled notification channels can prevent a notification. A verified write only confirms the entry in Event Viewer, not delivery. Confirm the matching rule appears in the monitor diagnostics and the notification reaches its destination. Then enable the production rules.

For Security log monitoring, verify that the relevant Windows audit policy actually generates the events you expect. For example, Event ID 4625 requires failed-logon auditing to be enabled.

## Notes and limitations

- This is a lightweight per-machine alerting service, not a SIEM or a central monitoring console.
- Event subscriptions begin at service startup; old events are not replayed.
- The service keeps cooldown state in memory. A service restart resets cooldowns.
- Failed notifications are logged but are not queued for later retry. Use a reliable SMTP relay/webhook and monitor the service's own Application log.
- Regex rules use the .NET regular-expression syntax and have a one-second match timeout.
- The SMS integration is generic. The request template must match the chosen provider's API.
- The project targets `net10.0-windows` and pins Microsoft package references to `10.0.12`.

## Project layout

```text
EventLogMonitor.sln
README.md
src/EventLogMonitor.Configurator/
  EventLogMonitor.Configurator.csproj
  Program.cs
  MainForm.cs
src/EventLogMonitor.Configurator/Ai/
  AiSettings.cs, AiSettingsDialog.cs, OllamaClient.cs, PromptBuilder.cs,
  RuleDraft.cs, RuleDrafter.cs, ScenarioCatalog.cs
docs/
  AI-RULE-DRAFTING.md
src/EventLogMonitor/
  EventLogMonitor.csproj
  Program.cs
  Options.cs
  EventSnapshot.cs
  EventLogMonitorWorker.cs
  NotificationDispatcher.cs
  appsettings.json
scripts/
  publish.ps1
  install.ps1
  uninstall.ps1
```

## AI rule drafting (added in 1.2)

The Rule Builder has an **Open AI chat** button. It uses a model served locally by Ollama; the monitoring service is not affected and does not use AI.

### Install and download the local model

Do this on the computer where you run **EventLogMonitor.Configurator.exe**:

1. Install Ollama for Windows from <https://ollama.com/download/windows> and start the Ollama app. Its local API should be available at `http://localhost:11434`.
2. Open PowerShell and download the default model:

   ```powershell
   ollama pull qwen2.5:7b
   ```

3. Confirm the model is installed:

   ```powershell
   ollama list
   ```

4. Open the Configurator, click **AI settings…**, leave the endpoint as `http://localhost:11434` and the model name as `qwen2.5:7b`, then click **Test connection**. It should report **Connected. The model is installed.**
5. Use **Open AI chat** in the Rule Builder. Review and apply the proposed rule, then click **Save configuration** to save it.

The model download is several gigabytes. A 7B model needs roughly 5–6 GB of free RAM; the first response may take longer while Ollama loads it. For a smaller machine, download `qwen2.5:3b` with `ollama pull qwen2.5:3b`, then set that exact model name in **AI settings…** and test the connection. For any other model, download it with `ollama pull <model-name>` and use the same name in AI settings.

The endpoint and model are saved in `ai-settings.json` beside the Configurator executable. They are separate from the service's `appsettings.json`. Ollama must be running whenever you use the AI features. The default local endpoint keeps prompts on this computer; if you configure a different machine as the endpoint, prompts are sent to that machine.

Full documentation: [docs/AI-RULE-DRAFTING.md](docs/AI-RULE-DRAFTING.md).

## Rule Builder GUI (added in 1.1)

The ZIP now includes a Windows Forms utility named **EventLogMonitor.Configurator.exe**. Use it instead of hand-editing the `Rules` JSON.

### Build and launch

1. Install the .NET 10 SDK on a Windows build computer.
2. Run `scripts\publish.ps1`.
3. Open the `publish` folder and run `EventLogMonitor.Configurator.exe` (run as Administrator to read Security logs and enumerate IIS configuration reliably).
4. Select the `appsettings.json` used by the service if the configurator did not select it automatically.
5. Select an Event Log, click **Load recent events**, then check the event sources, Event IDs and levels you want.
6. Optionally check one or more IIS application pools and enter a phrase in **Message contains**.
7. Click **Save rule**, then **Save configuration**.
8. Restart the `EventLogMonitor` Windows service to load the new rules.

The builder reads up to 600 recent events from the selected channel. It uses those entries to populate provider/source names, Event IDs and levels. The Event ID field also accepts manually typed comma-separated values, so an ID does not need to exist in the most recent sample. **Preview matches** shows which of the sampled events match the current selections. Preview is not a live test and does not send notifications.

An empty selection for Providers, Event IDs, Levels or Application Pools means **Any**. The Message contains field is a simple case-insensitive text search; no regular expressions are required. Existing advanced `MessageRegex` values remain supported by the service, but are not edited by the basic GUI.

### IIS application-pool matching

The builder obtains configured pool names through the IIS `Microsoft.Web.Administration` API when IIS management components are installed. You can refresh the list or add a pool name manually.

At runtime, the service attributes an event to an application pool using, in order:

- Explicit pool fields in the event XML (for example, fields whose names contain `AppPool`).
- An explicit `application pool 'Name'` reference in the rendered event message.
- The event's process ID matched against the live IIS worker-process list (`WorkerProcess.ProcessId` → `WorkerProcess.AppPoolName`). The live map refreshes every five seconds.

This allows many WAS events and events produced by an in-process `w3wp.exe` worker to be filtered by pool. It is not possible to attribute every Windows event to an application pool. In particular, an event that contains neither a pool name nor a process ID cannot be attributed. A process that has already exited may no longer be in the live worker-process map. With ASP.NET Core **out-of-process** hosting, the app runs in a child `dotnet.exe` process, so its PID is not necessarily the IIS `w3wp.exe` PID; do not assume that every such .NET event can be mapped to the pool. If a pool filter is selected, un-attributable events do not match that rule.

### IIS/.NET starter rules

The configurator has a **Restore IIS/.NET templates** button. It restores missing starter rules for:

- WAS application-pool failures in the System log (Event IDs 5002, 5011 and 5059).
- ASP.NET application errors in the Application log (Event ID 1309).
- .NET Runtime unhandled exceptions (Event ID 1026).
- Application crashes mentioning `w3wp.exe` (Event IDs 1000 and 1001).
- ASP.NET Core Module errors in the Application log, selected by provider name.

If a rule with a template name has been modified, the button warns before preserving that rule under a numbered name (for example, `Name01`) and restoring the original template. If that name is already in use, the next available number is used. Save the current editor changes first, or confirm discarding them when prompted; click **Save configuration** to persist the restored rules. Rules renamed by the user are treated as separate rules.

The unlabeled column in **Notification rules** shows `*` for rules that still match any of the original sample defaults, including the three non-IIS rules. Modified rules are not marked. Drag the divider to widen the table; hover over a rule or log name to see its full value if it is truncated.

Treat these as starting points, not a universal IIS event catalogue. Event sources and available channels vary by Windows/IIS/.NET installation. Load recent events on each target server and adjust the templates to its actual provider names and events. Microsoft documents WAS Event ID 5011 and the Application Error / .NET Runtime crash patterns in its IIS troubleshooting guidance: [IIS application-pool process crash troubleshooting](https://learn.microsoft.com/troubleshoot/developer/webapps/iis/site-behavior-performance/process-termination-crash). Microsoft also documents the Application Event Log sources used by ASP.NET Core Module: [Troubleshoot ASP.NET Core on IIS](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/iis/troubleshoot).

The GUI edits only the `EventLogMonitor` section. SMTP and SMS-provider credentials/settings remain in the existing `Notifications` section and are preserved when saving.
