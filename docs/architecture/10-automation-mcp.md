# 10 Automation and MCP

Melange has an **MCP server** (Model Context Protocol), so that AI agents such as Claude can inspect and edit schematics, configure
analyses, run simulations and query results. It runs headless or in the open app. There is no assistant built into Melange itself.

## One application layer

```mermaid
flowchart TB
    subgraph Frontends
        UI[Melange.App<br/>view models]
        CLI[Melange.Cli]
        MCP[Melange.Mcp<br/>MCP server]
    end
    APP[Melange.Application<br/>use cases: projects, edits, profiles,<br/>simulation, results, rendering]
    UI --> APP
    CLI --> APP
    MCP --> APP
    APP --> CORE[Schematic, Library, Netlist,<br/>Simulation, Results, IO]
```

- **`Melange.Application`**, which knows no UI, holds the use cases that the
  UI, the CLI and the MCP server share: open/save project, apply edit operations,
  query connectivity, manage simulation profiles, start/cancel runs, open results,
  sample and measure vectors.
- View models contain no domain logic. Every user action
  becomes a call into `Melange.Application`, and every document change is an
  edit operation ([03](03-schematic-model.md)). Anything a user can do, an agent can
  do, because both use the same API.
- A **document session** owns the current snapshot of an open project and applies
  operations one at a time, whoever sends them (UI, MCP). The immutable snapshot
  model makes this simple: each operation goes from snapshot to snapshot, and
  readers always see a consistent state.
- `Melange.Controls` draws sheets and plots to PNG and SVG without a window, with the drawing code of the screen. This gives agents a way to see what they built, and it
  also covers export.

## MCP server

Built on the official C# MCP SDK (`ModelContextProtocol.Core`; the hosting and ASP.NET Core packages
are not needed for stdio).

### Two hosting modes

| Mode | Transport | Use case |
|---|---|---|
| **Headless** | stdio: `melange mcp --project <path>` | Agent works on a project without a GUI (CI, scripted design exploration). Same services as the CLI |
| **Attached to the running app** | Streamable HTTP on `localhost` | Agent and user work in the same open project. Agent edits appear live in the editor and on the undo stack |

`Melange.Mcp` knows the project only through `IAgentHost`: the open session, the library, the simulators and
the run controller, and `InvokeAsync`, which runs edits and drawing on the thread that owns them. Headless,
`HeadlessHost` has a thread for that; in the app (`WindowAgentHost`) it is the UI thread. There, the agent's runs are
the window's runs, so their results show as if the user had pressed Run, and only the user opens projects.

`HttpAgentServer` serves the app's project with `HttpListener` and the SDK's `StreamableHttpServerTransport`, which
spares the installer the ASP.NET Core runtime. It listens on 127.0.0.1, port 47820 or any free one. *Settings > AI
agents* has the command and the configuration that connect a client.

### Tools

| Area | Tools |
|---|---|
| Project | `open_project` (also makes one), `get_project`, `list_sheets`, `save_project` |
| Schematic (read) | `get_sheet` (structured JSON: parts, pins, nets), `get_connectivity`, `run_erc`, `render_sheet` (PNG/SVG) |
| Schematic (edit) | `search_library`, `place_component`, `connect_pins`, `add_net_label`, `set_property` (also renames), `move_objects`, `delete_objects`, `add_directive`, `set_parameter`, `couple_inductors`, `set_model`, `delete_model` |
| Analysis | `list_profiles`, `upsert_profile` (analysis, sweeps, measurements and options as SPICE directives), `get_netlist` |
| Simulation | `list_simulators`, `set_simulator` (for the project), `run_simulation` (reports progress; answers after `waitSeconds` even if it still runs), `get_run_status`, `cancel_run`, `get_run_log` |
| Results | `list_vectors`, `get_vector_stats` (min/max/avg/RMS over a range), `sample_vectors` (interpolated at N points, or their min/max envelope), `evaluate_expression`, `measure` (frequency response, crossings, changes of a digital signal, distortion, noise), `render_plot` (also as a Nyquist plot) |

The schemas are kept in `tests/Melange.Mcp.Tests/golden/tools.json`, so a change to what agents see shows up in
review (`MELANGE_UPDATE_GOLDENS=1` writes it).

Resources expose read-only views (`melange://project`, `melange://sheets/{id}`,
`melange://runs/{id}/log`) for clients that prefer resources over tools.

Design notes:

- **Agent-friendly addressing.** Tools address parts by designator, pins by
  `designator.pin`, nets by name. `ObjectId`s are returned too, for exact follow-ups.
- **Wires find their own way.** `connect_pins` takes pins such as `R1.2` and `U1.out`. `WireRouter` finds a path
  around parts that never touches another net, and says so when there is none, so that an agent can use
  labels instead. Every connection is checked against the net list before the edit is made.
- **A pin that is a bus is one pin**, `X1.D[7:0]`, with its nets in order. `connect_pins` joins it to another with as many nets.
- **Complex values are dB and degrees**, as on the plot.
- **Bounded outputs.** Result tools never return raw million-point vectors; they
  return stats, decimated samples (reusing the min/max engine from
  [06](06-results.md)) or images.
- **Diagnostics are first-class.** ERC, netlist and simulator errors come back as
  structured diagnostics with object references, so an agent can fix its own mistakes.

### Safety and control

- The attached-mode server is **off by default**. The user enables it in Settings,
  it binds to localhost only and requires a token. The token stays the same between starts, so an agent
  is set up once. It is kept encrypted for the Windows user, and *New key* replaces it. Where it cannot be encrypted, it is new at
  each start. Requests from web pages (with an `Origin`) are refused.
- Each agent tool call that edits is **one named undo step** ("Agent: place R3"), so
  the user can review and revert. The status bar shows that agents can connect, and which one is working.
- Agents work within the project folder; no arbitrary file system access. Headless, only projects in the folder
  given with `--project` can be opened or made, links out of it are refused.
- **Nothing an agent writes can make the simulator touch files.** Directives are limited to `.param`, `.model`,
  `.func`, `.ic`, `.nodeset`, `.global` and `.temp`; a model can have only definitions inside; values and names are one line and cannot contain `file=`;
  model files can only be chosen by the user.
- **Agents cannot agree to native code.** A project with Verilog-A models or code blocks that the user has not agreed to does not run for an agent; the user runs it in Melange once.
  There is no tool and no option for it.
- **Simulator provisioning (downloads, installers) is not exposed over MCP.**
  Installing software stays a user action in Settings.
- Simulations started by agents use the same run folders and limits (timeouts,
  parallel runs) as user runs.
