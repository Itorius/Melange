# ngspice fixtures

Small result files written by ngspice, used by `Melange.Results.Tests` and `Melange.Simulators.Ngspice.Tests`. Each
`<case>.cir` is the netlist, in the form Melange writes. `tran`, `dc` and `noise-current` come from ngspice 42 on Linux,
`ac` and `noise` from ngspice 47 on Linux, and `op` and `tran-ascii` from ngspice 47 for Windows (run in Wine).
`digital.raw` and `digital-42.vcd` are from ngspice 42 and `digital-47.vcd` from ngspice 47, all on Linux. `ac-ascii`, `transfer-function` and `s-parameters` (two steps) are from ngspice 42. `noise-current` is `noise` with a source of 1 mA into the net `in` in place of the 5 V.

To make one again, put this `.spiceinit` next to the netlist and run `ngspice -b -r <case>.raw -o <case>.log <case>.cir`
in that folder (`ascii` for the text files):

```
set filetype=binary
set ngbehavior=ltpsa
```

A VCD file is written by commands, in a file next to the netlist that is run with `ngspice -b <file>`:

```
* t
.control
set noaskquit
source digital.cir
run digital.raw
eprvcd melange_d_c melange_d_q melange_d_bus > digital.vcd
quit
.endc
.end
```

Expected values in the tests come from circuit theory, not from the files.
