# Melange architecture plan

| # | Document | What it decides |
|---|----------|-----------------|
| 00 | [Overview](00-overview.md) | Goals, non-goals, principles, the big picture |
| 01 | [UI framework](01-ui-framework.md) | Avalonia vs WPF vs WinUI, runtime and libraries |
| 02 | [Solution layout](02-solution-layout.md) | Projects, dependency rules, threading |
| 03 | [Schematic model](03-schematic-model.md) | Document model, connectivity, undo, hierarchy, component library |
| 04 | [Netlist generation](04-netlisting.md) | Pipeline from schematic to simulator-specific netlist |
| 05 | [Simulator adapters](05-simulators.md) | Backend abstraction, process vs shared library, dialects, detection |
| 06 | [Results and waveforms](06-results.md) | Raw-file parsing, data storage, expressions, plotting |
| 07 | [File formats](07-file-formats.md) | Project, schematic, symbol and run files; import/export |
| 08 | [Roadmap and testing](08-roadmap.md) | Milestones and test strategy |
| 09 | [Open questions](09-open-questions.md) | Decisions that need the project owner |
| 10 | [Automation and MCP](10-automation-mcp.md) | Shared application layer; future MCP server for AI agents |
| 11 | [Design system](11-design-system.md) | Theme tokens, light/dark, typography, density, and where colours may be named |
| 12 | [Installer and updates](12-releases.md) | How a release is packed and how installed copies update |
| 13 | [Optimizer](13-optimizer.md) | How part values are found for a target, and how it is simulated |

Each document ends with a **Decisions** list. Anything marked *proposed* is a
recommendation that still needs sign-off; see [09](09-open-questions.md).
