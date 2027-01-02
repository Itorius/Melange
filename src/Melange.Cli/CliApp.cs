using System.Globalization;
using System.Reflection;
using Melange.Application;
using Melange.Application.Export;
using Melange.Application.Models;
using Melange.Application.Optimization;
using Melange.Application.Settings;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.IO;
using Melange.Library.Sources;
using Melange.Mcp;
using Melange.Results;
using Melange.Results.Digital;
using Melange.Schematic;
using Melange.Simulation;
using Melange.Simulators.LTspice;
using Melange.Simulators.LTspice.Library;
using Melange.Simulators.Ngspice;

namespace Melange.Cli;

/// <summary>
/// The headless command line (docs/architecture/02-solution-layout.md): netlist a project, run it,
/// print result vectors. Exit codes: 0 success, 1 failure (diagnostics say why), 2 usage error.
/// </summary>
public static class CliApp
{
    public const int Success = 0;
    public const int Failure = 1;
    public const int Usage = 2;

    private const string Help = """
        Usage:
          melange netlist <project.mproj> [--profile <name>] [--dialect ltspice|ngspice]
              Print the netlist for a simulation profile.
          melange run <project.mproj> [--profile <name>] [--simulator ltspice|ngspice] [--simulator-path <exe>] [--timeout <seconds>] [--allow-models]
              Run a profile and print a summary of the results. Verilog-A models and code blocks in the project run
              as native code: --allow-models agrees to compile and load them, now and later. Only for projects you trust.
          melange optimize <project.mproj> [--profile <name>] [--save] [--simulator ltspice|ngspice] [--simulator-path <exe>] [--timeout <seconds>] [--allow-models]
              Find the values that reach the goals of a profile's optimizer. --save puts them into the project.
          melange import <schematic.asc> [--output <folder>]
              Make a project from an LTspice schematic, in a new folder (default: next to it, with its name),
              and list what was not carried over. The schematic is not changed.
          melange export <project.mproj> [--output <schematic.asc>] [--profile <name>] [--overwrite]
              Make an LTspice schematic of a project (default: next to it, with its name), with the symbols and
              blocks it needs in files beside it. The profile becomes its analysis (default: the active one).
          melange vectors <file.raw> [--names <a,b,...>] [--max-points <n>]
              Print vectors from a result file, sampled to at most n points per step (default 50).
          melange touchstone <file.raw> [--output <file.s2p>] [--step <n>] [--overwrite]
              Write the S-parameters of a result file as Touchstone (default: next to it, with its name). Of a
              sweep, one step: the first, or the one --step names.
          melange mcp [--project <folder or project.mproj>] [--simulator-path <exe>]
              Serve the project to an AI agent over MCP on standard input and output, until the agent leaves.
              The agent can work only in that folder (default: the current one).
          melange --version

        A profile is optional when the project has only one.
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (args is ["--version"])
        {
            output.WriteLine(typeof(CliApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown");
            return Success;
        }

        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            (args.Length == 0 ? error : output).Write(Help);
            return args.Length == 0 ? Usage : Success;
        }

        if (!Arguments.TryParse(args[1..], out var arguments, out var problem))
        {
            error.WriteLine(problem);
            return Usage;
        }

        if (KnownOptions.TryGetValue(args[0], out var known) && arguments.Names.FirstOrDefault(n => !known.Contains(n)) is { } unknown)
        {
            return UsageError(error, $"'{args[0]}' has no option --{unknown}.");
        }

        try
        {
            return args[0] switch
            {
                "netlist" => Netlist(arguments, output, error),
                "run" => await RunProfileAsync(arguments, output, error, cancellationToken).ConfigureAwait(false),
                "optimize" => await OptimizeAsync(arguments, output, error, cancellationToken).ConfigureAwait(false),
                "import" => Import(arguments, output, error),
                "export" => Export(arguments, output, error),
                "vectors" => Vectors(arguments, output, error),
                "touchstone" => WriteTouchstone(arguments, output, error),
                "mcp" => await ServeAgentAsync(arguments, error, cancellationToken).ConfigureAwait(false),
                _ => UsageError(error, $"Unknown command '{args[0]}'."),
            };
        }
        catch (UsageException e)
        {
            return UsageError(error, e.Message);
        }
        catch (FailureException e)
        {
            error.WriteLine(e.Message);
            return Failure;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error.WriteLine(e.Message);
            return Failure;
        }
    }

    private static readonly Lazy<LTspiceModelLibrary?> InstalledModels = new(() =>
        LTspiceLocator.Find(HostEnvironment.Current).FirstOrDefault()?.LibraryFolder is { } folder ? new LTspiceModelLibrary(folder) : null);

    private static readonly Dictionary<string, HashSet<string>> KnownOptions = new()
    {
        ["netlist"] = new(StringComparer.OrdinalIgnoreCase) { "profile", "dialect" },
        ["run"] = new(StringComparer.OrdinalIgnoreCase) { "profile", "simulator", "simulator-path", "timeout", "allow-models" },
        ["optimize"] = new(StringComparer.OrdinalIgnoreCase) { "allow-models", "profile", "save", "simulator", "simulator-path", "timeout" },
        ["import"] = new(StringComparer.OrdinalIgnoreCase) { "output" },
        ["export"] = new(StringComparer.OrdinalIgnoreCase) { "output", "profile", "overwrite" },
        ["vectors"] = new(StringComparer.OrdinalIgnoreCase) { "names", "max-points" },
        ["touchstone"] = new(StringComparer.OrdinalIgnoreCase) { "output", "step", "overwrite" },
        ["mcp"] = new(StringComparer.OrdinalIgnoreCase) { "project", "simulator-path" },
    };

    /// <summary>The backend for an id from the command line (a usage error) or from the project (a failure).</summary>
    private static Melange.Simulation.ISimulatorBackend Backend(SimulatorRegistry simulators, string? fromCommandLine, string? fromProject, string what)
    {
        if (fromCommandLine is not null)
        {
            return simulators.Find(fromCommandLine) ?? throw new UsageException($"Unknown {what} '{fromCommandLine}'.");
        }

        var id = fromProject ?? LTspiceBackend.SimulatorId;
        return simulators.Find(id) ?? throw new FailureException($"The project prefers the simulator '{id}', which this version of Melange does not support. Choose one with --{(what == "dialect" ? "dialect" : "simulator")}.");
    }

    private static int UsageError(TextWriter error, string message)
    {
        error.WriteLine(message);
        error.Write(Help);
        return Usage;
    }

    /// <summary>Every simulator, LTspice first: it runs a project that does not say what to use.</summary>
    /// <param name="simulatorPath">Where one of them is, from the command line.</param>
    /// <param name="simulator">Which one that is; null to go by the name of the program.</param>
    private static SimulatorRegistry Simulators(string? simulatorPath = null, string? simulator = null)
    {
        var isNgspice = simulator is null
            ? Path.GetFileName(simulatorPath)?.Contains(NgspiceBackend.SimulatorId, StringComparison.OrdinalIgnoreCase) == true
            : simulator.Equals(NgspiceBackend.SimulatorId, StringComparison.OrdinalIgnoreCase);
        return new([
            new LTspiceBackend(HostEnvironment.Current, isNgspice ? null : simulatorPath),
            new NgspiceBackend(HostEnvironment.Current, isNgspice ? simulatorPath : null, LTspiceModels),
        ]);
    }

    /// <summary>The models of the installed LTspice, which ngspice can use too; null when it is not installed.</summary>
    private static LTspiceModelLibrary? LTspiceModels() => InstalledModels.Value;

    private static NetlistService Netlists() => new(Catalog());

    private static SimulationService Simulation() => new(Netlists(), null, Models(), Code());

    private static VerilogAModels Models() => VerilogAModels.ForUser(() => new SettingsStore(SettingsStore.DefaultPath()).Load().Settings.OpenVafExecutable);

    private static CodeBlocks Code()
    {
        return CodeBlocks.ForUser(() => Saved().CppCompilerExecutable, verilatorPath: () => Saved().VerilatorExecutable, ghdlPath: () => Saved().GhdlExecutable);

        static UserSettings Saved() => new SettingsStore(SettingsStore.DefaultPath()).Load().Settings;
    }

    private static SimulationRunOptions Options(Arguments arguments, TimeSpan? timeout) => new(timeout)
    {
        AgreeToModels = arguments.Has("allow-models") ? (_, _) => ValueTask.FromResult(true) : null,
        AgreeToCode = arguments.Has("allow-models") ? (_, _) => ValueTask.FromResult(true) : null,
    };

    /// <summary>The built-in parts, LTspice's (from its installation, or its basic parts when it is not installed) and those of the model libraries in the app's settings.</summary>
    /// <param name="stateFolder">Where the list of LTspice's parts is kept for the next time; null to not keep it.</param>
    private static LibraryCatalog Catalog(string? stateFolder = null)
    {
        var catalog = LibraryCatalog.CreateBasic();
        catalog.Add((ILibrarySource?)LTspiceLibrarySource.For(LTspiceLocator.Find(HostEnvironment.Current).FirstOrDefault(), null, stateFolder) ?? new LTspicePrimitives());
        catalog.Add(new ImportedModels(new SettingsStore(SettingsStore.DefaultPath()).Load().Settings.ModelLibraries));
        return catalog;
    }

    private static int Import(Arguments arguments, TextWriter output, TextWriter error)
    {
        var file = arguments.Positional ?? throw new UsageException("Give an LTspice schematic (.asc).");
        if (!Path.GetExtension(file).Equals(ProjectImport.LTspiceExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new UsageException($"{file} is not an LTspice schematic (.asc).");
        }

        var name = Path.GetFileNameWithoutExtension(file);
        var folder = arguments.Option("output") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, name);
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
        {
            throw new FailureException($"{folder} is not empty. Give another folder with --output.");
        }

        var (session, report) = ProjectImport.FromLTspice(file, Catalog());
        var project = Path.Combine(folder, name + ".mproj");
        session.Save(project);
        WriteDiagnostics(report, session.Schematic, error);
        output.WriteLine($"Project: {project}");
        output.WriteLine($"Profiles: {(session.Profiles.Count == 0 ? "none" : string.Join(", ", session.Profiles.Select(p => p.Name)))}");
        return Success;
    }

    private static int Export(Arguments arguments, TextWriter output, TextWriter error)
    {
        var session = OpenProject(arguments, error);
        if (session is null)
        {
            return Failure;
        }

        var project = session.Project;
        if (arguments.Option("profile") is { } profile)
        {
            project = project with { ActiveProfile = PickProfile(session, profile).Name };
        }

        var file = Path.GetFullPath(arguments.Option("output") ?? Path.ChangeExtension(session.Path!, ProjectImport.LTspiceExtension));
        if (!Path.GetExtension(file).Equals(ProjectImport.LTspiceExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new UsageException($"{file} is not an LTspice schematic (.asc).");
        }

        var folder = Path.GetDirectoryName(file)!;
        var export = LTspiceExport.Create(project, Catalog(), new LTspiceDialect(), Path.GetFileNameWithoutExtension(file));
        if (!arguments.Has("overwrite"))
        {
            var there = export.Conflicts(folder).ToList();
            if (File.Exists(file))
            {
                there.Insert(0, Path.GetFileName(file));
            }

            if (there.Count > 0)
            {
                throw new FailureException($"{folder} has {string.Join(", ", there)} already. Replace with --overwrite, or give another file with --output.");
            }
        }

        export.Write(folder);
        WriteDiagnostics(export.Report, session.Schematic, error);
        foreach (var written in export.Files)
        {
            output.WriteLine(Path.Combine(folder, written.Name));
        }

        return Success;
    }

    private static int Netlist(Arguments arguments, TextWriter output, TextWriter error)
    {
        var session = OpenProject(arguments, error);
        if (session is null)
        {
            return Failure;
        }

        var profile = PickProfile(session, arguments.Option("profile"));
        var backend = Backend(Simulators(), arguments.Option("dialect"), session.Project.PreferredSimulator, "dialect");

        var result = Netlists().Netlist(session.Schematic, profile, backend.Dialect, $"{session.Project.Name} - {profile.Name}");
        WriteDiagnostics(result.Diagnostics, session.Schematic, error);
        output.Write(result.Artifact.Text);
        return result.HasErrors ? Failure : Success;
    }

    private static async Task<int> RunProfileAsync(Arguments arguments, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var timeout = Timeout(arguments); // before touching any file
        var session = OpenProject(arguments, error);
        if (session is null)
        {
            return Failure;
        }

        var profile = PickProfile(session, arguments.Option("profile"));
        if (await LocateAsync(arguments, session, error, cancellationToken).ConfigureAwait(false) is not var (backend, installation))
        {
            return Failure;
        }

        error.WriteLine($"Running {profile.Name} on {backend.DisplayName} {installation.Version} ({installation.Executable})");
        var runs = new RunController(Simulation());
        var result = await runs.RunAsync(session, profile.Name, backend, installation, Options(arguments, timeout), cancellationToken).ConfigureAwait(false);

        WriteDiagnostics(result.Diagnostics, session.Schematic, error);
        if (result.Diagnostics.Any(d => d.Code is VerilogAModels.NotAllowedCode or CodeBlocks.NotAllowedCode))
        {
            error.WriteLine("If you trust the project, --allow-models agrees to them here.");
        }

        output.WriteLine($"Outcome: {result.Outcome.Status.ToString().ToLowerInvariant()}{(result.Outcome.Message is { } m ? $" ({m})" : "")}");
        output.WriteLine($"Time: {result.Outcome.Duration.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture)} s");
        if (result.Folder is { } folder)
        {
            output.WriteLine($"Run folder: {folder.Path}");
        }

        using (var dataset = result.Dataset)
        {
            if (dataset is not null)
            {
                foreach (var plot in dataset.Plots)
                {
                    output.WriteLine($"{plot.Name}: {plot.PointCount} points{(plot.IsStepped ? $" in {plot.Steps.Count} steps" : "")}");
                    foreach (var vector in ResultsService.ListVectors(plot))
                    {
                        output.WriteLine($"  {vector.Name,-24} {vector.Kind.ToString().ToLowerInvariant(),-9} {vector.Unit,-2} {(vector.IsComplex ? "complex" : Value(plot, vector.Name))}".TrimEnd());
                    }
                }
            }
        }

        return result.Outcome.Succeeded && result.Dataset is not null ? Success : Failure;

        // An operating point and a transfer function are values, not curves.
        static string Value(Plot plot, string name) =>
            plot is { Scale: null, PointCount: 1 } && plot.Find(name) is { } vector ? vector[0].ToString("G6", CultureInfo.InvariantCulture) : "";
    }

    private static async Task<int> OptimizeAsync(Arguments arguments, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var timeout = Timeout(arguments); // before touching any file
        var session = OpenProject(arguments, error);
        if (session is null)
        {
            return Failure;
        }

        var profile = PickProfile(session, arguments.Option("profile"));
        if (profile.Optimization is not { IsEmpty: false })
        {
            throw new FailureException($"{profile.Name} has nothing to optimize. Choose values to change and goals on the Optimize tab of the profile.");
        }

        if (await LocateAsync(arguments, session, error, cancellationToken).ConfigureAwait(false) is not var (backend, installation))
        {
            return Failure;
        }

        error.WriteLine($"Optimizing {profile.Name} on {backend.DisplayName} {installation.Version} ({installation.Executable})");
        var runs = new RunController(Simulation());
        var result = await runs.OptimizeAsync(session, profile.Name, backend, installation, Options(arguments, timeout), cancellationToken: cancellationToken).ConfigureAwait(false);

        WriteDiagnostics(result.Diagnostics, session.Schematic, error);
        if (result.Diagnostics.Any(d => d.Code is VerilogAModels.NotAllowedCode or CodeBlocks.NotAllowedCode))
        {
            error.WriteLine("If you trust the project, --allow-models agrees to them here.");
        }

        output.WriteLine($"Outcome: {result.Status.ToString().ToLowerInvariant()}");
        output.WriteLine($"Simulations: {result.Simulations.ToString(CultureInfo.InvariantCulture)}");
        foreach (var value in result.Values)
        {
            output.WriteLine($"  {value.Name}: {value.BeforeText} -> {value.AfterText}");
        }

        foreach (var goal in result.Goals)
        {
            output.WriteLine($"  {goal.Goal.Subject}: {goal.BeforeText} -> {goal.AfterText} (target {goal.TargetText}, {(goal.IsMet ? "reached" : "not reached")})");
        }

        if (arguments.Has("save") && result.Edit is { } edit)
        {
            session.Execute(edit);
            session.Save();
            output.WriteLine($"Saved: {session.Path}");
        }

        return result.Status == OptimizationStatus.Reached ? Success : Failure;
    }

    /// <summary>The time limit from the command line.</summary>
    private static TimeSpan? Timeout(Arguments arguments) => arguments.Option("timeout") is not { } seconds
        ? null
        : double.TryParse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && double.IsFinite(s) && s > 0 && s <= TimeSpan.MaxValue.TotalSeconds
            ? TimeSpan.FromSeconds(s)
            : throw new UsageException($"'{seconds}' is not a number of seconds.");

    /// <summary>The simulator to run on; null, and says so, when it is not installed.</summary>
    private static async Task<(ISimulatorBackend Backend, SimulatorInstallation Installation)?> LocateAsync(Arguments arguments, DocumentSession session, TextWriter error, CancellationToken cancellationToken)
    {
        var chosen = arguments.Option("simulator") ?? session.Project.PreferredSimulator ?? LTspiceBackend.SimulatorId;
        var backend = Backend(Simulators(arguments.Option("simulator-path"), chosen), arguments.Option("simulator"), session.Project.PreferredSimulator, "simulator");
        var installation = (await backend.DetectAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        if (installation is null)
        {
            error.WriteLine($"{backend.DisplayName} was not found. Install it, or give its location with --simulator-path.");
            return null;
        }

        return (backend, installation);
    }

    /// <summary>The MCP server (docs/architecture/10-automation-mcp.md) on standard input and output.</summary>
    private static async Task<int> ServeAgentAsync(Arguments arguments, TextWriter error, CancellationToken cancellationToken)
    {
        if (arguments.Positional is { } extra)
        {
            throw new UsageException($"Unexpected argument '{extra}'. Give the project with --project.");
        }

        var path = Path.GetFullPath(arguments.Option("project") ?? ".");
        var folder = Directory.Exists(path) ? path
            : File.Exists(path) ? Path.GetDirectoryName(path)!
            : throw new FailureException($"{path} does not exist.");

        using var host = new HeadlessHost(folder, Catalog(AppFolders.State()), Simulators(arguments.Option("simulator-path")), Models(), Code());
        var project = folder != path ? Path.GetFileName(path) : host.Projects() is [var only] ? only : null;
        if (project is not null)
        {
            try
            {
                await host.OpenAsync(project, create: false, cancellationToken).ConfigureAwait(false);
            }
            catch (ToolException e)
            {
                throw new FailureException(e.Message);
            }
        }

        // Reading LTspice's parts for the first time can take most of a minute: better now than when the agent asks for one.
        _ = host.Library.ScanAsync(cancellationToken);

        // Standard output carries the protocol; anything else written there would break it.
        var console = Console.Out;
        Console.SetOut(TextWriter.Null);
        try
        {
            error.WriteLine($"Melange MCP server for {folder}{(project is null ? "" : $", with {project} open")}");
            await using var input = Console.OpenStandardInput();
            await using var protocol = Console.OpenStandardOutput();
            await AgentServer.RunAsync(host, input, protocol, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Ctrl+C is a normal end.
        }
        finally
        {
            Console.SetOut(console);
        }

        return Success;
    }

    private static int Vectors(Arguments arguments, TextWriter output, TextWriter error)
    {
        var path = arguments.Positional ?? throw new UsageException("Give a result file.");
        if (!File.Exists(path))
        {
            error.WriteLine($"{path} does not exist.");
            return Failure;
        }

        var maxPoints = 50;
        if (arguments.Option("max-points") is { } text && (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxPoints) || maxPoints < 1))
        {
            throw new UsageException($"'{text}' is not a positive number of points.");
        }

        Dataset? dataset;
        try
        {
            dataset = ResultsService.Open(path, Simulators());
        }
        catch (Exception e) when (e is RawFormatException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"{path} could not be read: {e.Message}");
            return Failure;
        }

        if (dataset is null)
        {
            error.WriteLine($"{path} is not a result file any supported simulator writes.");
            return Failure;
        }

        using (dataset)
        {
            if (dataset.Plots.Count == 0)
            {
                error.WriteLine($"{path} holds no results.");
                return Failure;
            }

            if (dataset.Plots.Count > 1)
            {
                error.WriteLine($"{path} holds {dataset.Plots.Count} plots; showing the first, {dataset.Plots[0].Name}.");
            }

            var plot = dataset.Plots[0];
            var names = arguments.Option("names")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var vectors = names is null
                ? plot.Vectors.Concat(plot.Digital.Select(d => plot.Find(d.Name)!)).ToList()
                : names.Select(n => plot.Find(n) ?? throw new UsageException($"{path} has no vector '{n}'. It has: {string.Join(", ", ResultsService.ListVectors(plot).Select(v => v.Name))}."))
                    .Where(v => !ReferenceEquals(v, plot.Scale)) // the scale is always the first column
                    .ToList();

            var columns = new List<string>();
            if (plot.IsStepped)
            {
                columns.Add("step");
            }

            if (plot.Scale is { } scale)
            {
                columns.Add(scale.Name);
            }

            foreach (var vector in vectors)
            {
                columns.AddRange(vector.IsComplex ? [$"mag({vector.Name})", $"phase({vector.Name})"] : [vector.Name]);
            }

            output.WriteLine(string.Join('\t', columns));
            foreach (var step in plot.Steps)
            {
                foreach (var offset in ResultsService.SampleIndices(step.Count, maxPoints))
                {
                    var i = step.Start + offset;
                    var row = new List<string>();
                    if (plot.IsStepped)
                    {
                        row.Add(step.Parameters.Count > 0 ? string.Join(' ', step.Parameters.Select(p => $"{p.Key}={ResultsService.Format(p.Value)}")) : (step.Index + 1).ToString(CultureInfo.InvariantCulture));
                    }

                    if (plot.Scale is { } s)
                    {
                        row.Add(ResultsService.Format(s[i]));
                    }

                    foreach (var vector in vectors)
                    {
                        if (vector.IsComplex)
                        {
                            var value = vector.GetComplex(i);
                            row.Add(ResultsService.Format(value.Magnitude));
                            row.Add(ResultsService.Format(value.Phase * 180 / Math.PI));
                        }
                        else
                        {
                            // A digital signal has its state here, which can be unknown.
                            row.Add(vector is { Kind: VectorKind.Digital, Storage: DigitalStorage digital } && digital.StateAt(i) is { } state
                                ? state.ToText() : ResultsService.Format(vector[i]));
                        }
                    }

                    output.WriteLine(string.Join('\t', row));
                }
            }
        }

        return Success;
    }

    private static int WriteTouchstone(Arguments arguments, TextWriter output, TextWriter error)
    {
        var path = arguments.Positional ?? throw new UsageException("Give a result file.");
        var step = 1;
        if (arguments.Option("step") is { } text && (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out step) || step < 1))
        {
            throw new UsageException($"'{text}' is not the number of a step; the first is 1.");
        }

        if (!File.Exists(path))
        {
            throw new FailureException($"{path} does not exist.");
        }

        try
        {
            using var dataset = ResultsService.Open(path, Simulators()) ?? throw new FailureException($"{path} is not a result file any supported simulator writes.");
            if (Touchstone.PlotOf(dataset) is not { } plot)
            {
                throw new FailureException($"{path} has no S-parameters.");
            }

            if (step > plot.Steps.Count)
            {
                throw new FailureException($"{path} has {plot.Steps.Count} {(plot.Steps.Count == 1 ? "step" : "steps")}.");
            }

            var file = Path.GetFullPath(arguments.Option("output") ?? Path.ChangeExtension(path, Touchstone.Extension(SParameterVectors.PortCount(plot))));
            if (File.Exists(file) && !arguments.Has("overwrite"))
            {
                throw new FailureException($"{file} is there already. Replace it with --overwrite, or give another file with --output.");
            }

            if (dataset.PortImpedances.Count == 0)
            {
                error.WriteLine($"The impedance of the ports is not known, because the netlist is not next to the results; the file says {Touchstone.DefaultImpedance:0} ohm.");
            }

            var parameters = plot.Steps[step - 1].Parameters;
            var title = dataset.Title.TrimStart('*', ' ');
            string[] comments = parameters.Count == 0 ? [title] : [title, string.Join(' ', parameters.Select(p => $"{p.Key}={ResultsService.Format(p.Value)}"))];
            OutputFile.Write(file, stream => Touchstone.Write(stream, dataset, step - 1, comments));
            output.WriteLine(file);
            return Success;
        }
        catch (Exception e) when (e is RawFormatException or IOException or UnauthorizedAccessException)
        {
            throw new FailureException($"{path} could not be exported: {e.Message}");
        }
    }

    private static DocumentSession? OpenProject(Arguments arguments, TextWriter error)
    {
        var path = arguments.Positional ?? throw new UsageException("Give a project file (.mproj) or folder.");
        if (Directory.Exists(path))
        {
            var projects = Directory.GetFiles(path, "*.mproj");
            path = projects.Length == 1 ? projects[0] : throw new UsageException($"{path} holds {projects.Length} project files; name one.");
        }

        var (session, diagnostics) = DocumentSession.Open(path);

        // Moving parameters and models off the sheets does not change the circuit, and what is said about it is for the app.
        WriteDiagnostics(diagnostics.Where(d => d.Code != ProjectStore.MovedDefinitionsCode), session?.Schematic, error);
        return session;
    }

    private static Melange.Analysis.SimulationProfile PickProfile(DocumentSession session, string? name)
    {
        if (name is not null)
        {
            return session.FindProfile(name) ?? throw new UsageException($"The project has no profile '{name}'. It has: {string.Join(", ", session.Profiles.Select(p => p.Name))}.");
        }

        return session.Profiles.Count switch
        {
            0 => throw new FailureException("The project has no simulation profiles."),
            1 => session.Profiles[0],
            _ => throw new UsageException($"Choose a profile with --profile: {string.Join(", ", session.Profiles.Select(p => p.Name))}."),
        };
    }

    /// <summary>Prints diagnostics with the objects they point at named as the user knows them (R1, label out).</summary>
    public static void WriteDiagnostics(IEnumerable<Diagnostic> diagnostics, SchematicDocument? schematic, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(error);
        foreach (var diagnostic in diagnostics)
        {
            var objects = diagnostic.Objects.Count == 0 ? "" : $" [{string.Join(", ", diagnostic.Objects.Select(id => NameOf(id, schematic)))}]";
            error.WriteLine(diagnostic + objects);
        }
    }

    private static string NameOf(ObjectId id, SchematicDocument? schematic) =>
        schematic?.FindSheetOf(id)?.Find(id) switch
        {
            ComponentInstance c => c.Designator,
            { } item => item.Describe(),
            null => schematic?.DescribeDefinition(id) ?? id.ToString(),
        };

    /// <summary>One positional argument, <c>--name value</c> options and flags.</summary>
    private sealed class Arguments
    {
        private static readonly HashSet<string> Flags = new(StringComparer.OrdinalIgnoreCase) { "allow-models", "overwrite", "save" };

        private readonly Dictionary<string, string> _options = new(StringComparer.OrdinalIgnoreCase);

        public string? Positional { get; private set; }

        public IEnumerable<string> Names => _options.Keys;

        /// <summary>Whether an option without a value was given.</summary>
        public bool Has(string name) => _options.ContainsKey(name);

        public string? Option(string name) => _options.GetValueOrDefault(name);

        public static bool TryParse(string[] args, out Arguments arguments, out string? problem)
        {
            arguments = new Arguments();
            problem = null;
            for (var i = 0; i < args.Length; i++)
            {
                if (args[i].StartsWith("--", StringComparison.Ordinal))
                {
                    if (Flags.Contains(args[i][2..]))
                    {
                        arguments._options[args[i][2..]] = "";
                        continue;
                    }

                    if (i + 1 >= args.Length)
                    {
                        problem = $"{args[i]} needs a value.";
                        return false;
                    }

                    arguments._options[args[i][2..]] = args[++i];
                }
                else if (arguments.Positional is null)
                {
                    arguments.Positional = args[i];
                }
                else
                {
                    problem = $"Unexpected argument '{args[i]}'.";
                    return false;
                }
            }

            return true;
        }
    }

    private sealed class UsageException(string message) : Exception(message);

    /// <summary>Not the user's typing but the input's content: exit code 1 without the usage text.</summary>
    private sealed class FailureException(string message) : Exception(message);
}
