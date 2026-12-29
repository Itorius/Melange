# Melange architecture

How Melange is built. The documents describe what the code does now; what is not built yet is marked as planned, and the
[roadmap](08-roadmap.md) lists it.

| # | Document | What it covers |
|---|----------|----------------|
| 00 | [Overview](00-overview.md) | Goals, non-goals, principles, the big picture |
| 01 | [UI framework](01-ui-framework.md) | Why Avalonia, runtime and libraries, how the UI is put together |
| 02 | [Solution layout](02-solution-layout.md) | Projects, dependency rules, threading |
| 03 | [Schematic model](03-schematic-model.md) | Document model, connectivity, undo, hierarchy, component library |
| 04 | [Netlist generation](04-netlisting.md) | Pipeline from schematic to simulator-specific netlist |
| 05 | [Simulator adapters](05-simulators.md) | Backend abstraction, LTspice, live results, installing it, run folders |
| 06 | [Results and waveforms](06-results.md) | Raw-file parsing, data storage, expressions, plotting |
| 07 | [File formats](07-file-formats.md) | Project, schematic, symbol and run files; import/export |
| 08 | [Roadmap and testing](08-roadmap.md) | What is built, what is planned, and how it is tested |
| 10 | [Automation and MCP](10-automation-mcp.md) | Shared application layer and the MCP server for AI agents |
| 11 | [Design system](11-design-system.md) | Theme tokens, light/dark, typography, density, and where colours may be named |
| 12 | [Installer and updates](12-releases.md) | How a release is packed and how installed copies update |
| 13 | [Optimizer](13-optimizer.md) | How part values are found for a target, and how it is simulated |
