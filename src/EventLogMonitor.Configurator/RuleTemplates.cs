using EventLogMonitor;

namespace EventLogMonitor.Configurator;

internal static class RuleTemplates
{
    public static EventRule[] Defaults() =>
    [
        new()
        {
            Kind = RuleKind.Include,
            Name = "Generic application crashes (optional)", Enabled = false, LogName = "Application",
            EventIds = [1000, 1001], CooldownSeconds = 60
        },
        new()
        {
            Kind = RuleKind.Include,
            Name = "Unexpected service termination", LogName = "System",
            EventIds = [7031, 7034], Providers = ["Service Control Manager"], CooldownSeconds = 60
        },
        new()
        {
            Kind = RuleKind.Include,
            Name = "Failed Windows logon", Enabled = false, LogName = "Security",
            EventIds = [4625], Providers = ["Microsoft-Windows-Security-Auditing"], CooldownSeconds = 300
        },
        .. IisTemplates()
    ];

    public static EventRule[] IisTemplates() =>
    [
        new()
        {
            Kind = RuleKind.Include,
            Name = "IIS – WAS application pool failures", LogName = "System",
            EventIds = [5002, 5011, 5059], Levels = ["Error", "Warning"], CooldownSeconds = 60
        },
        new()
        {
            Kind = RuleKind.Include,
            Name = "ASP.NET application errors", LogName = "Application",
            EventIds = [1309], Levels = ["Error", "Warning"], CooldownSeconds = 60
        },
        new()
        {
            Kind = RuleKind.Include,
            Name = ".NET Runtime unhandled exceptions", LogName = "Application",
            EventIds = [1026], Providers = [".NET Runtime"], Levels = ["Error"], CooldownSeconds = 60
        },
        new()
        {
            Kind = RuleKind.Include,
            Name = "IIS worker process crashes (w3wp.exe)", LogName = "Application",
            EventIds = [1000, 1001], MessageContains = "w3wp.exe", CooldownSeconds = 60
        },
        new()
        {
            Kind = RuleKind.Include,
            Name = "ASP.NET Core Module errors", LogName = "Application",
            Providers = ["IIS AspNetCore Module", "IIS AspNetCore Module V2", "IIS Express AspNetCore Module"],
            Levels = ["Error", "Warning"], CooldownSeconds = 60
        }
    ];

    public static bool Matches(EventRule rule, EventRule template) =>
        rule.Kind == template.Kind && rule.Name == template.Name && rule.Enabled == template.Enabled && rule.LogName == template.LogName &&
        rule.EventIds.ToHashSet().SetEquals(template.EventIds) &&
        rule.Providers.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(template.Providers) &&
        rule.Levels.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(template.Levels) &&
        rule.ApplicationPools.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(template.ApplicationPools) &&
        rule.MessageContains == template.MessageContains && rule.MessageRegex == template.MessageRegex &&
        rule.CooldownSeconds == template.CooldownSeconds &&
        rule.NotifyEmail == template.NotifyEmail && rule.NotifySms == template.NotifySms;

    public static List<EventRule> ModifiedIisRules(List<EventRule> rules, EventRule[] templates) =>
        rules.Where(rule => templates.Any(template =>
            string.Equals(rule.Name, template.Name, StringComparison.OrdinalIgnoreCase) &&
            !Matches(rule, template))).ToList();

    public static int RestoreIisRules(List<EventRule> rules, EventRule[] templates, List<EventRule> modified)
    {
        foreach (var rule in modified)
        {
            var originalName = rule.Name;
            var suffix = 1;
            string name;
            do { name = originalName + suffix++.ToString("D2"); }
            while (rules.Any(existing => string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase)) ||
                   templates.Any(template => string.Equals(template.Name, name, StringComparison.OrdinalIgnoreCase)));
            rule.Name = name;
        }

        var restored = 0;
        foreach (var template in templates)
        {
            if (rules.Any(rule => string.Equals(rule.Name, template.Name, StringComparison.OrdinalIgnoreCase))) continue;
            rules.Add(template);
            restored++;
        }
        return restored;
    }
}
