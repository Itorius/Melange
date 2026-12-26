# LTspice fixtures

Small result files written by LTspice 26.2.1 on Windows, used by `Melange.Results.Tests`.
Each `<case>.net` is the netlist; `<case>.raw`, `<case>.op.raw` and `<case>.log` are what
`LTspice.exe -b <case>.net` wrote next to it (`tran-ascii` was run with `-b -ascii`).
`noise` has a transistor, a diode, a MOSFET, a JFET and a transistor in a block, with device
models written for it. The title line in its `.raw` was a path and was replaced.

To regenerate after an LTspice update, run each netlist the same way, delete the `.db` and
`.log.raw` side files, and check the tests: expected values come from circuit theory and
the logs' own `.meas` results, not from the files themselves.
