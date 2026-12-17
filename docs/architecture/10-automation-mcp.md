# 10 Automation and MCP

Owner requirement (2026-12-17): Melange should support **MCP** (Model Context
Protocol) in the future.

Reading of the requirement: Melange exposes an **MCP server**, so that AI agents
(Claude and other MCP clients) can inspect and edit schematics, configure analyses,
run simulations and query results. Owner decision: **server first**. Melange acting as an MCP
*client* (an assistant built into the app) will be decided after the server ships.

The MCP server itself is a later milestone. What matters **now** is that the
architecture does not need to change to add it. That is the main point of this
document.

## Consequence for the architecture today: one application layer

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

- A new UI-free project, **`Melange.Application`**, holds the use cases that the
  UI, the CLI and the MCP server share: open/save project, apply edit operations,
  query connectivity, manage simulation profiles, start/cancel runs, open results,
  sample/measure vectors, render a sheet or plot to an image.
- **Rule from M1 on:** view models contain no domain logic. Every user action
  becomes a call into `Melange.Application`, and every document change is an
  edit operation ([03](03-schematic-model.md)). Anything a user can do, an agent can
  do, because both use the same API.
- A **document session** owns the current snapshot of an open project and applies
  operations one at a time, whoever sends them (UI, MCP). The immutable snapshot
  model makes this simple: each operation goes from snapshot to snapshot, and
  readers always see a consistent state.
- Rendering of sheets and plots to PNG/SVG lives below the UI (shared drawing code,
  rendered headlessly with Skia). This gives agents a way to see what they built, and it
  also covers export.

## MCP server design (later milestone)

Built on the official C# MCP SDK (`ModelContextProtocol` NuGet package, stable
since v1.0 in March 2026).

### Two hosting modes

| Mode | Transport | Use case |
|---|---|---|
| **Headless** | stdio: `melange mcp --project <path>` | Agent works on a project without a GUI (CI, scripted design exploration). Same services as the CLI |
| **Attached to the running app** | Streamable HTTP on `localhost` | Agent and user work in the same open project. Agent edits appear live in the editor and on the undo stack |

### Tools (first cut)

| Area | Tools |
|---|---|
| Project | `open_project`, `get_project`, `list_sheets`, `save_project` |
| Schematic (read) | `get_sheet` (structured JSON: parts, pins, nets), `get_connectivity`, `run_erc`, `render_sheet` (PNG/SVG) |
| Schematic (edit) | `search_library`, `place_component`, `connect_pins` (by pin reference such as `R1.2` to `U1.out`, with simple orthogonal auto-routing, since agents should not have to compute coordinates), `add_net_label`, `set_property`, `move_objects`, `delete_objects` |
| Analysis | `list_profiles`, `upsert_profile`, `get_netlist` (for a dialect) |
| Simulation | `list_simulators`, `run_simulation` (long-running; reports progress, cancellable), `get_run_status`, `get_run_log` |
| Results | `list_vectors`, `get_vector_stats` (min/max/avg/RMS over a range), `sample_vectors` (decimated to N points), `evaluate_expression`, `measure`, `render_plot` |

Resources expose read-only views (`melange://project`, `melange://sheets/{id}`,
`melange://runs/{id}/log`) for clients that prefer resources over tools.

Design notes:

- **Agent-friendly addressing.** Tools address parts by designator, pins by
  `designator.pin`, nets by name. `ObjectId`s are returned too, for exact follow-ups.
- **Bounded outputs.** Result tools never return raw million-point vectors; they
  return stats, decimated samples (reusing the min/max engine from
  [06](06-results.md)) or images.
- **Diagnostics are first-class.** ERC, netlist and simulator errors come back as
  structured diagnostics with object references, so an agent can fix its own mistakes.

### Safety and control

- The attached-mode server is **off by default**. The user enables it in Settings,
  it binds to localhost only and requires a per-session token.
- Each agent tool call that edits is **one named undo step** ("Agent: place R3"), so
  the user can review and revert. The editor shows an indicator while an agent is connected.
- Agents work within the open project folder; no arbitrary file system access.
- **Simulator provisioning (downloads, installers) is not exposed over MCP.**
  Installing software stays a user action in Settings.
- Simulations started by agents use the same run folders and limits (timeouts,
  parallel runs) as user runs.

## Decisions

- *Proposed:* `Melange.Application` as the single use-case layer for UI, CLI and
  MCP, introduced in M1. View models stay thin.
- *Proposed:* MCP server with headless (stdio) and attached (localhost HTTP) modes,
  built on the official C# SDK, as a later milestone.
- *Proposed:* provisioning is never exposed over MCP; agent edits are undoable steps.
