using System.Collections.Frozen;

namespace Melange.Library.VerilogA;

/// <summary>
/// The names that ngspice 47 looks up among its own devices and models before those of loaded ones, so that a module can't have them. Case does not matter.
/// </summary>
internal static class SimulatorNames
{
    private static readonly FrozenSet<string> Taken = string.Join(' ',
        // Devices.
        "asrc b3soidd b3soifd b3soipd b4soi bjt bsim1 bsim2 bsim3 bsim3v0 bsim3v1 bsim3v32 bsim4 bsim4v5 bsim4v6 bsim4v7 bsim4soi cccs ccvs cswitch capacitor cpllines diode",
        "hfet1 hfet2 hicum2 hisim2 hisimhv1 hisimhv2 inductor isource jfet jfet2 ltra mes mesa mos1 mos2 mos3 mos6 mos9 mutual nbjt nbjt2 ndev numd numd2 numos resistor soi3",
        "switch tranline transline urc vbic vccs vcvs vdmos vsource",

        // Kinds of .model.
        "c cpl csw d l ltra nbjt ndev nhfet njf nmf nmos npn nsoi numd numos phfet pjf pmf pmos pnp poly psoi r res sw txl urc vdmos vdmosn vdmosp",

        // XSPICE models.
        "adc_bridge astate aswitch bidi_bridge capacitoric climit cmeter core cpline cpmlin d_and d_buffer d_cosim d_dff d_dlatch d_dt d_fdiv d_genlut d_inverter d_jkff d_lut",
        "d_nand d_nor d_open_c d_open_e d_or d_osc d_process d_pulldown d_pullup d_pwm d_ram d_source d_srff d_srlatch d_state d_tff d_to_real d_tristate d_xnor d_xor",
        "dac_bridge delay divide filesource gain hyst ilimit inductoric int lcouple limit lmeter memristor mlin msopen mult multi_input_pwl oneshot ota potentiometer pswitch pwl",
        "pwlts real_delay real_gain real_to_v s_xfer seegen sidiode sine slew spice2poly square summer table2d table3d tline triangle xfer zener")
        .Split(' ').ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsTaken(string name) => Taken.Contains(name);
}
