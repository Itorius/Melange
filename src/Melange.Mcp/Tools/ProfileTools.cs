using System.Collections.Immutable;
using System.ComponentModel;
using System.Text.RegularExpressions;
using Melange.Analysis;
using Melange.Application;
using Melange.Netlist;
using ModelContextProtocol.Server;

namespace Melange.Mcp.Tools;

/// <summary>Simulation profiles, written as the SPICE directives an agent knows, and the netlist they make.</summary>
internal sealed partial class ProfileTools(ToolContext context)
{
    [McpServerTool(Name = "list_profiles", Title = "List profiles", ReadOnly = true, OpenWorld = false)]
    [Description("The simulation profiles, each with its analysis, sweeps, measurements and options as SPICE directives.")]
    public string ListProfiles() => AgentJson.Write(new { Profiles = context.Session.Profiles.Select(p => Describe(p)) });

    [McpServerTool(Name = "upsert_profile", Title = "Make or change profile", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("""
        Makes a simulation profile, or changes the one with that name: what is left out stays as it is.
        Everything is written as SPICE directives, in which M is milli and Meg is mega.
        """)]
    public Task<string> UpsertProfile(
        [Description("The profile's name, such as Bode.")] string name,
        [Description("The analysis, such as .tran 5m, .ac dec 20 1 1Meg, .dc V1 0 5 0.1, .noise V(out) V1 dec 20 1 1Meg, .tf V(out) V1 (gain, input and output resistance), .sp dec 20 1Meg 1G (S-parameters between melange-basic:rfport parts, only on ngspice; a 1 at the end adds the noise figure) or .op. Needed for a new profile. .ac needs a source with an ac value.")] string? analysis = null,
        [Description("Sweeps that repeat the analysis, such as .step param R list 1k 2k 5k. An empty list removes them.")] string[]? sweeps = null,
        [Description("Measurements the simulator takes, such as .meas vmax MAX V(out) or .meas t TRIG V(in)=0.5 RISE=1 TARG V(out)=0.5 RISE=1. An empty list removes them.")] string[]? measurements = null,
        [Description("Simulator options by name, such as {\"reltol\": \"1e-4\"}. They replace the ones there are.")] Dictionary<string, string>? options = null) => context.EditAsync(_ =>
    {
        name = ToolContext.OneLine(name, "A profile name");
        var existing = context.Session.FindProfile(name);
        ImmutableArray<ParameterSweep> nested = [];
        SimulationAnalysis parsed;
        if (analysis is null)
        {
            parsed = existing?.Analysis ?? throw new ToolException($"There is no profile '{name}' yet. Give its analysis, such as .tran 5m.");
        }
        else
        {
            parsed = AnalysisDirective.Parse(ToolContext.OneLine(analysis, "The analysis"), out nested, out var reason)
                ?? throw new ToolException($"'{analysis}' is not an analysis a profile can have. {reason ?? "Use .tran, .ac, .dc, .noise, .tf, .sp or .op."}");
        }

        var profile = (existing ?? new SimulationProfile(name, parsed)) with { Analysis = parsed };
        if (sweeps is not null || !nested.IsEmpty)
        {
            profile = profile with { Sweeps = [.. nested, .. (sweeps ?? []).Select(Sweep)] };
        }

        if (measurements is not null)
        {
            profile = profile with { Measurements = [.. measurements.Select(Measure)] };
        }

        if (options is not null)
        {
            profile = options.Aggregate(profile with { Options = ImmutableSortedDictionary<string, string>.Empty }, (p, o) => OptionValue().IsMatch(o.Value ?? "")
                ? p.WithOption(o.Key, o.Value!)
                : throw new ToolException($"The option {o.Key} needs a number or a word, not '{o.Value}'."));
        }

        var problems = profile.Validate();
        if (problems.Any(p => p.IsError))
        {
            throw new ToolException(string.Join(" ", problems.Where(p => p.IsError).Select(p => p.Message)));
        }

        ProjectEdit edit = existing is null ? new AddProfile(profile) : new UpdateProfile(existing.Name, profile);
        return ($"{(existing is null ? "add" : "change")} profile {profile.Name}", edit, _ => Describe(profile));
    });

    [McpServerTool(Name = "get_netlist", Title = "Get netlist", ReadOnly = true, OpenWorld = false)]
    [Description("The SPICE netlist of a profile as the simulator gets it, and the problems found making it.")]
    public string GetNetlist(
        [Description("The profile's name; not needed when the project has one.")] string? profile = null,
        [Description("The simulator to write it for; the project's when left out.")] string? simulator = null)
    {
        var session = context.Session;
        var picked = context.Profile(profile);
        var result = new NetlistService(context.Host.Library).Netlist(session.Schematic, picked, context.Backend(simulator).Dialect, $"{session.Project.Name} - {picked.Name}");
        return AgentJson.Write(new
        {
            Profile = picked.Name,
            Netlist = result.Artifact.Text.ReplaceLineEndings("\n"),
            Problems = ProblemView.Of(RunTracker.Ordered(result.Diagnostics), session.Schematic),
        });
    }

    private object Describe(SimulationProfile profile)
    {
        var dialect = context.Backend().Dialect;
        var document = new Elaborator(context.Host.Library).Elaborate(context.Session.Schematic, profile, profile.Name, dialect).Document;
        return new
        {
            profile.Name,
            Directives = dialect.ProfileLines(document),
            Tolerance = profile.Tolerance is null ? null : "Repeats the analysis with parts moved within their tolerances.",
            Problems = SchematicTools.Any(ProblemView.Of(profile.Validate(), context.Session.Schematic)),
        };
    }

    private static ParameterSweep Sweep(string text) => SweepDirective.Parse(ToolContext.OneLine(text, "A sweep"))
        ?? throw new ToolException($"'{text}' is not a sweep a profile can have. Write it as .step param R list 1k 2k, .step param R 1k 10k 1k, .step dec param C 1n 1u 5 or .step V1 0 5 1.");

    private static Measurement Measure(string text) => MeasurementDirective.Parse(ToolContext.OneLine(text, "A measurement"))
        ?? throw new ToolException($"'{text}' is not a measurement a profile can have. Write it as .meas name MAX V(out) FROM=1m TO=2m (also MIN, AVG, RMS, PP, INTEG), .meas name FIND V(out) AT=1m, .meas name FIND V(out) WHEN V(in)=0.5 or .meas name TRIG V(a)=1 RISE=1 TARG V(b)=1 RISE=1. Formulas over results go in evaluate_expression.");

    [GeneratedRegex(@"^[\w.+\-]+$")]
    private static partial Regex OptionValue();
}
