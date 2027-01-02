#include <algorithm>
#include "melange.h"

// A voltage regulator for a buck converter
struct BuckController : melange::Block
{
    InputBus<12> code;  // The output voltage, from the ADC
    Output high;        // Gate of the P-channel transistor to the input, on at 0
    Output low;         // Gate of the N-channel transistor to ground, on at 1

    Parameter target = 5;      // Output voltage
    Parameter range = 8;       // Voltage at which the ADC ends
    Parameter period = 2e-6;   // Of the switching, in seconds
    Parameter pause = 60e-9;   // Both transistors are off for so long
    Parameter ramp = 500e-6;   // Time to reach the output voltage
    Parameter kp = 0.26;       // Duty cycle for 1 V of error
    Parameter ki = 4500;       // And for 1 V during a second
    Parameter kd = 3.7e-6;     // And for 1 V per second

    enum class Phase { Measure, SwitchOn, SwitchOff, Freewheel };

    Phase phase = Phase::Measure;
    double next = 0;  // When the next period starts
    double on = 0;    // How long this one is on
    double sum = 0;
    double last = 0;

    void start() override
    {
        high = 1;
        wakeAt(period);
    }

    // Each period has four steps, and each one says when the next one is.
    void wake() override
    {
        switch (phase) {
        case Phase::Measure:
            next = time() + period;
            on = regulate() * period;
            low = 0;
            phase = Phase::SwitchOn;
            wakeAfter(pause);
            break;
        case Phase::SwitchOn:
            high = 0;
            phase = Phase::SwitchOff;
            wakeAfter(on);
            break;
        case Phase::SwitchOff:
            high = 1;
            phase = Phase::Freewheel;
            wakeAfter(pause);
            break;
        case Phase::Freewheel:
            low = 1;
            phase = Phase::Measure;
            wakeAt(next);
            break;
        }
    }

    // A PID controller. Gives the part of the period that is on.
    double regulate()
    {
        const double wanted = target * std::min(1.0, time() / ramp);
        const double error = wanted - code * range / 4096;
        sum = std::clamp(sum + ki * error * period, 0.0, 0.9);
        const double duty = kp * error + sum + kd * (error - last) / period;
        last = error;
        return std::clamp(duty, 0.02, 0.9);
    }
};
