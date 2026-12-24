using Prism.Agents.Definition;
using Prism.Agents.Sandbox;

namespace Prism.Agents.Tenancy;

/// <summary>The rule that a tenant's setting may narrow the deployment's and never widen it (design 09, section 2; TEN-5). It is applied
/// twice: <see cref="Check"/> when settings are written, which refuses a wider value with <c>settings.exceeds_deployment</c> naming the field;
/// and <see cref="Narrow"/> on every read, which clamps a stored value that a lowered deployment value made wider, and reports it, because the
/// deployment's configuration can change after a tenant's settings were written.</summary>
/// <remarks>The kinds of field: an allow-list (tools, network destinations) is the intersection; a limit or a ceiling is the lower; a switch
/// that widens (content capture) is on only when both are; a level (the sandbox's minimum isolation) is the higher; a period (retention) is the
/// tenant's, within the deployment's bounds (WP-3.10).</remarks>
internal static class SettingsNarrowing
{
    // A tenant's tool policy that sets no highest class of its own has the highest there is, which therefore never counts as wider: the
    // deployment's applies.
    private static readonly Tools.ToolRisk Unrestricted = new ToolPolicy().MaxRisk;

    /// <summary>Every problem of settings about to be written: each field that would widen the deployment's, and each value that is not valid.</summary>
    public static IReadOnlyList<ConfigurationError> Check(TenantSettings settings, DeploymentPolicy deployment)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(deployment);
        var errors = new List<ConfigurationError>();
        if (settings.LimitCeiling is { } ceiling)
        {
            errors.AddRange(RunLimitsRules.Check(ceiling, ceiling: null, "LimitCeiling"));
            errors.AddRange(LimitsAbove(ceiling, deployment.LimitCeiling).Select(name => Wider($"LimitCeiling:{name}",
                "The ceiling is above the deployment's (Prism:Agents:Limits:Ceiling).", "Lower it to the deployment's ceiling or below.")));
        }

        var tools = settings.Tools ?? new ToolPolicy();
        if (!Enum.IsDefined(tools.MaxRisk))
        {
            errors.Add(new(AgentErrorCodes.ConfigurationInvalid, "Tools:MaxRisk", $"The risk class {(int)tools.MaxRisk} is not a class.", "Use ReadOnly, StateChanging or Destructive."));
        }
        else if (tools.MaxRisk > deployment.MaxRisk && tools.MaxRisk != Unrestricted)
        {
            errors.Add(Wider("Tools:MaxRisk", $"The tenant permits {tools.MaxRisk}, and the deployment {deployment.MaxRisk} at most (Prism:Agents:Tools:MaxRisk).",
                $"Set it to {deployment.MaxRisk} or lower."));
        }

        if (tools.Allowed is { } allowed && deployment.AllowedTools is { } permitted)
        {
            errors.AddRange(allowed.Where(t => !permitted.Contains(t, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).Select(t => Wider($"Tools:Allowed:{t}",
                $"The deployment does not permit the tool '{t}' (Prism:Agents:Tools:Allowed).", "Remove it from the tenant's list.")));
        }

        if (settings.CaptureContent && !deployment.CaptureContent)
        {
            errors.Add(Wider("CaptureContent", "The deployment captures no content (Prism:Agents:Telemetry:CaptureContent).", "Turn it off for the tenant."));
        }

        var sandbox = settings.Sandbox ?? new SandboxPolicy();
        if (sandbox.MinimumIsolation is { } level)
        {
            if (!Enum.IsDefined(level) || level == SandboxIsolation.None)
            {
                errors.Add(new(AgentErrorCodes.ConfigurationInvalid, "Sandbox:MinimumIsolation", $"The level {level} is not a minimum.",
                    "Use SharedKernel, UserSpaceKernel or VirtualMachine, or leave it unset for the deployment's."));
            }
            else if (!level.Satisfies(deployment.SandboxMinimum))
            {
                errors.Add(Wider("Sandbox:MinimumIsolation", $"The minimum {level} is below the deployment's {deployment.SandboxMinimum} (Prism:Agents:Sandbox:MinimumIsolation).",
                    $"Raise it to {deployment.SandboxMinimum} or above, or leave it unset."));
            }
        }

        if (sandbox.Limits is { } limits)
        {
            errors.AddRange(limits.NotPositive().Select(name => new ConfigurationError(AgentErrorCodes.LimitsInvalid, $"Sandbox:Limits:{name}",
                "The limit is not positive.", "Set it above zero, or leave the limits unset for the deployment's.")));
            errors.AddRange(limits.Above(deployment.SandboxLimits).Select(name => Wider($"Sandbox:Limits:{name}",
                "The limit is above the deployment's (Prism:Agents:Sandbox:Limits).", "Lower it to the deployment's limit or below.")));
        }

        if (sandbox.NetworkDestinations is { } destinations)
        {
            errors.AddRange(destinations.Where(d => !deployment.SandboxDestinations.Contains(d)).Distinct().Select(d => Wider($"Sandbox:NetworkDestinations:{d}",
                $"The deployment does not allow the destination {d} (Prism:Agents:Sandbox:AllowedDestinations).", "Remove it from the tenant's list.")));
        }

        var retention = settings.Retention ?? new RetentionSettings();
        foreach (var (name, period) in new[] { (nameof(RetentionSettings.Runs), retention.Runs), (nameof(RetentionSettings.Sessions), retention.Sessions) })
        {
            if (period is not { } value)
            {
                continue;
            }

            if (value <= TimeSpan.Zero)
            {
                errors.Add(new(AgentErrorCodes.ConfigurationInvalid, $"Retention:{name}", $"The period {value} is not positive.", "Set it above zero, or leave it unset for the deployment's."));
            }
            else if (value < deployment.RetentionMinimum || deployment.RetentionMaximum is { } maximum && value > maximum)
            {
                errors.Add(Wider($"Retention:{name}",
                    $"The period {value} is outside the deployment's bounds, from {deployment.RetentionMinimum} to {(deployment.RetentionMaximum is { } m ? m.ToString() : "no maximum")} (Prism:Agents:Retention:Minimum and Maximum).",
                    "Set it within the bounds, or leave it unset for the deployment's."));
            }
        }

        return errors;
    }

    /// <summary>The settings in effect: every field narrowed to the deployment's, with the fields that had to be clamped. Every member of the
    /// result is resolved: the tools allowed and the sandbox's level, limits and destinations are the effective values, never null.</summary>
    public static (TenantSettings Settings, IReadOnlyList<string> Clamped) Narrow(TenantSettings? settings, DeploymentPolicy deployment)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        settings ??= new TenantSettings();
        var clamped = new List<string>();

        var ceiling = deployment.LimitCeiling;
        if (settings.LimitCeiling is { } own)
        {
            clamped.AddRange(LimitsAbove(own, deployment.LimitCeiling).Select(name => $"LimitCeiling:{name}"));
            ceiling = own.NarrowTo(deployment.LimitCeiling);
        }

        var tools = settings.Tools ?? new ToolPolicy();
        var risk = tools.MaxRisk;
        if (!Enum.IsDefined(risk) || risk > deployment.MaxRisk)
        {
            if (risk != Unrestricted)
            {
                clamped.Add("Tools:MaxRisk");
            }

            risk = deployment.MaxRisk;
        }

        var allowed = tools.Allowed;
        if (deployment.AllowedTools is { } permitted)
        {
            if (allowed is null)
            {
                allowed = permitted;
            }
            else
            {
                clamped.AddRange(allowed.Where(t => !permitted.Contains(t, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).Select(t => $"Tools:Allowed:{t}"));
                allowed = [.. allowed.Where(t => permitted.Contains(t, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal)];
            }
        }

        var capture = settings.CaptureContent;
        if (capture && !deployment.CaptureContent)
        {
            clamped.Add("CaptureContent");
            capture = false;
        }

        var sandbox = settings.Sandbox ?? new SandboxPolicy();
        var minimum = deployment.SandboxMinimum;
        if (sandbox.MinimumIsolation is { } level)
        {
            if (Enum.IsDefined(level) && level.Satisfies(deployment.SandboxMinimum))
            {
                minimum = level;
            }
            else
            {
                clamped.Add("Sandbox:MinimumIsolation");
            }
        }

        var limits = deployment.SandboxLimits;
        if (sandbox.Limits is { } ownLimits)
        {
            clamped.AddRange(ownLimits.Above(deployment.SandboxLimits).Select(name => $"Sandbox:Limits:{name}"));
            limits = ownLimits.NarrowTo(deployment.SandboxLimits);
        }

        var destinations = deployment.SandboxDestinations;
        if (sandbox.NetworkDestinations is { } ownDestinations)
        {
            clamped.AddRange(ownDestinations.Where(d => !deployment.SandboxDestinations.Contains(d)).Distinct().Select(d => $"Sandbox:NetworkDestinations:{d}"));
            destinations = [.. ownDestinations.Where(deployment.SandboxDestinations.Contains).Distinct()];
        }

        var retention = settings.Retention ?? new RetentionSettings();
        TimeSpan? Bound(TimeSpan? period, string name)
        {
            if (period is not { } value)
            {
                return null;
            }

            var bounded = value < deployment.RetentionMinimum ? deployment.RetentionMinimum
                : deployment.RetentionMaximum is { } maximum && value > maximum ? maximum
                : value;
            if (bounded != value)
            {
                clamped.Add($"Retention:{name}");
            }

            return bounded;
        }

        return (settings with
        {
            Retention = new RetentionSettings { Runs = Bound(retention.Runs, nameof(RetentionSettings.Runs)), Sessions = Bound(retention.Sessions, nameof(RetentionSettings.Sessions)) },
            LimitCeiling = ceiling,
            Tools = tools with { Allowed = allowed, MaxRisk = risk },
            CaptureContent = capture,
            Sandbox = new SandboxPolicy { MinimumIsolation = minimum, Limits = limits, NetworkDestinations = destinations },
        }, clamped);
    }

    /// <summary>The names of the fields of one version that differ from another, for the audit record of a change: names, never values.</summary>
    public static IReadOnlyList<string> ChangedFields(TenantSettings? before, TenantSettings after)
    {
        ArgumentNullException.ThrowIfNull(after);
        before ??= new TenantSettings();
        var changed = new List<string>();
        if (!Equals(before.LimitCeiling, after.LimitCeiling))
        {
            changed.Add(nameof(TenantSettings.LimitCeiling));
        }

        if (!Equals(before.Tools, after.Tools))
        {
            changed.Add(nameof(TenantSettings.Tools));
        }

        if (before.CaptureContent != after.CaptureContent)
        {
            changed.Add(nameof(TenantSettings.CaptureContent));
        }

        if (!Equals(before.Sandbox, after.Sandbox))
        {
            changed.Add(nameof(TenantSettings.Sandbox));
        }

        if (!Equals(before.Retention ?? new RetentionSettings(), after.Retention ?? new RetentionSettings()))
        {
            changed.Add(nameof(TenantSettings.Retention));
        }

        if (!Equals(before.Approvals ?? new Approvals.TenantApprovalPolicy(), after.Approvals ?? new Approvals.TenantApprovalPolicy()))
        {
            changed.Add(nameof(TenantSettings.Approvals));
        }

        return changed;
    }

    // The limits of a ceiling that are above the deployment's. A cost the tenant leaves unset is the deployment's, not wider.
    private static IEnumerable<string> LimitsAbove(RunLimits own, RunLimits deployment) =>
        RunLimitsRules.Check(own, deployment, string.Empty)
            .Where(e => e.Code == AgentErrorCodes.LimitsAboveCeiling && !(e.Setting == nameof(RunLimits.MaxCost) && own.MaxCost is null))
            .Select(e => e.Setting);

    private static ConfigurationError Wider(string field, string message, string fix) => new(AgentErrorCodes.SettingsExceedsDeployment, field, message, fix);
}
