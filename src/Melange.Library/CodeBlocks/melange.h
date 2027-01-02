// What a code block of Melange is written with. Melange writes this file and builds blocks with its own copy of it, so changes here have no effect.
//
// A block is a struct that derives from melange::Block. Its members of these types are its pins and parameters, in the order they are written:
//
//   Input clk;             a pin that the block reads
//   Output pwm;            a pin that the block sets
//   InputBus<8> adc;       a bus of 8 nets, adc[7:0], as one number
//   OutputBus<4> count;
//   Parameter gain = 0.5;  a value that each block on the schematic can set
//
// All other members are the state of the block. Every block on the schematic has its own.
#pragma once

#include <cstdint>
#include <limits>

namespace melange {

/// A pin that the block reads. It is the number on it, 0 or 1 for a single pin.
template <int Width>
class InputBus {
    static_assert(Width >= 1 && Width <= 64, "a bus has 1 to 64 nets");

public:
    static constexpr int width = Width;

    operator std::uint64_t() const { return now_; }
    std::uint64_t value() const { return now_; }

    /// The number with its highest bit as the sign.
    std::int64_t toSigned() const { return static_cast<std::int64_t>(now_ << (64 - Width)) >> (64 - Width); }

    bool bit(int index) const { return ((now_ >> index) & 1) != 0; }

    /// Whether this is what changed, for changed().
    bool changed() const { return now_ != before_; }

    /// Whether it went from 0 to 1 just now, and from 1 to 0.
    bool rose() const { static_assert(Width == 1, "only a single pin rises"); return now_ && !before_; }
    bool fell() const { static_assert(Width == 1, "only a single pin falls"); return !now_ && before_; }

private:
    friend struct Access;
    std::uint64_t now_ = 0;
    std::uint64_t before_ = 0;
};

using Input = InputBus<1>;

/// A pin that the block sets. It keeps its value until the block sets another one, and is 0 at first.
template <int Width>
class OutputBus {
    static_assert(Width >= 1 && Width <= 64, "a bus has 1 to 64 nets");

public:
    static constexpr int width = Width;

    OutputBus() = default;
    OutputBus(const OutputBus&) = default;
    OutputBus& operator=(const OutputBus&) = default;

    /// Sets the number; of one that is too large, the lowest bits.
    OutputBus& operator=(std::uint64_t value)
    {
        now_ = value & (~std::uint64_t{0} >> (64 - Width));
        return *this;
    }

    operator std::uint64_t() const { return now_; }
    std::uint64_t value() const { return now_; }

private:
    friend struct Access;
    std::uint64_t now_ = 0;
};

using Output = OutputBus<1>;

/// A value that each block on the schematic can set. What is written in the source is the default.
class Parameter {
public:
    Parameter(double value) : value_(value) {}
    operator double() const { return value_; }
    double value() const { return value_; }

private:
    friend struct Access;
    double value_;
};

class Block {
public:
    /// Called once when the simulation starts. The parameters and inputs have their values.
    virtual void start() {}

    /// Called when an input changed.
    virtual void changed() {}

    /// Called at the time that wakeAfter or wakeAt asked for.
    virtual void wake() {}

    virtual ~Block() = default;

protected:
    using Input = melange::Input;
    using Output = melange::Output;
    using Parameter = melange::Parameter;
    template <int Width> using InputBus = melange::InputBus<Width>;
    template <int Width> using OutputBus = melange::OutputBus<Width>;

    /// The time of the simulation in seconds.
    double time() const { return time_; }

    /// Has wake() called in so many seconds, once. Only the last call counts.
    void wakeAfter(double seconds) { wake_ = time_ + seconds; }

    /// Has wake() called at a time of the simulation, once. Only the last call counts.
    void wakeAt(double time) { wake_ = time; }

    /// Has wake() not called.
    void cancelWake() { wake_ = never; }

private:
    friend struct Access;
    static constexpr double never = std::numeric_limits<double>::infinity();
    double time_ = 0;
    double wake_ = never;
};

}  // namespace melange
