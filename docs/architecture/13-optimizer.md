# 13 Optimizer

Set a target, such as a cutoff of 10 kHz, and Melange finds the part values that reach it. The settings belong to a
simulation profile (`SimulationProfile.Optimization`) and are on the Optimize tab of the Simulation setup;
`melange optimize` does the same from the command line.

## What can be set

- **Values to change** (`OptimizationVariable`, at most 10): a part with a number for its value (`R1`, or `X1:R1` in a block), or
  a parameter that a `.param` on a top sheet gives a number. Each has a smallest and a largest value (by default a tenth of and
  ten times what it is now) and may be limited to the E6, E12, E24 or E96 series. A part in a sheet that is used as several blocks
  changes in all of them.
- **Goals** (`OptimizationGoal`): a measurement of the profile, or for an AC analysis a cutoff, the gain at a frequency, the peak
  gain, the unity gain frequency or a stability margin of a signal or expression. A goal is a value to hit within a percentage, or a limit.
- **Simulations at most** (300 by default). It ends sooner when every goal is reached.

Problems with these settings do not keep the profile from running in the ordinary way.

## How it is simulated

`TunedCircuit` writes many sets of values into one netlist. A parameter counts the sets, and each value looks itself up:

```
.param melange_opt_1={table(melange_opt_set,0,1000,1,1010,2,990)}
.step param melange_opt_set 0 2 1
```

So a batch of up to 32 sets is one run of the simulator, which is much faster than 32 runs. It also means:

- The profile's own sweeps and tolerance runs are left out while optimizing. A parameter that only a sweep defines gets the sweep's
  first value.
- A `.step` directive on a sheet is an error.
- One set the simulator gives up on fails the whole batch, so a failed batch is halved until that set is found. It
  counts as "no result", and the others are kept.

The present values run first and alone. When they fail, the optimizer stops with the messages of that run.
Its runs are in `.melange/optimizer/` while they go on, are deleted when they are read, and never show up in the run history.
Only one run or optimization goes on at a time (`RunController`).

## How the values are found

`ParameterSearch` works with the logarithm of each value (unless its range includes zero), since parts are chosen by ratio.

1. From the present values, it moves each value a little to see how each result reacts, and steps towards the goals
   (Levenberg-Marquardt), trying several step lengths in one batch. Limits that are kept do not count.
2. When that gets stuck, or there is nothing to measure, such as a cutoff outside the simulated frequencies, it tries values spread evenly over the ranges
   and starts again from the best.
3. Values from a series are chosen last. The reaction found in step 1 predicts which combinations come closest; those are simulated, and values
   that are free make up for the rest.

With more values than goals there are many answers. It starts from the present values and takes the shortest way, so the result stays close to
the circuit as it is. There are no random numbers: the same problem gives the same answer.

It finds a good answer, not provably the best one. "Not every goal can be reached" means that it found none within the limits and the number of
simulations.

## Result

`OptimizationResult` has every value and goal before and after, and a `SchematicEdit` that applies the values. Nothing changes until the user
applies it, and it is one undo step. A `.param` is changed in place: the rest of the directive stays as it was written.

## Decisions

- The settings are stored per profile, since goals are read from its analysis.
- Melange does the search itself instead of using a simulator's optimizer. LTspice has none, and other simulators will work the same way
  through their netlist dialect.
- Values are never applied on their own.
