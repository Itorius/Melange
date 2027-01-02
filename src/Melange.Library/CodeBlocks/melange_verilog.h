// Runs a module, which Verilator has turned into C++, as a block.
#pragma once

#include "melange_host.h"
#include "verilated.h"
#include "verilated_save.h"

#include <cmath>
#include <cstdio>
#include <cstring>
#include <memory>
#include <string>
#include <vector>

namespace melange {

using Bytes = std::vector<std::uint8_t>;

/// Writes the state of a module to memory.
class StateWriter final : public VerilatedSerialize {
public:
    explicit StateWriter(Bytes& bytes) : bytes_(bytes) { m_isOpen = true; }
    ~StateWriter() override { StateWriter::flush(); }

    void flush() override
    {
        bytes_.insert(bytes_.end(), m_bufp, m_cp);
        m_cp = m_bufp;
    }

private:
    Bytes& bytes_;
};

/// Reads it again.
class StateReader final : public VerilatedDeserialize {
public:
    explicit StateReader(const Bytes& bytes) : bytes_(bytes)
    {
        m_isOpen = true;
        m_endp = m_bufp;
    }

private:
    const Bytes& bytes_;
    std::size_t at_ = 0;

    void fill() override
    {
        const auto left = static_cast<std::size_t>(m_endp - m_cp);
        std::memmove(m_bufp, m_cp, left);
        const auto more = std::min(bufferSize() - left, bytes_.size() - at_);
        std::memcpy(m_bufp + left, bytes_.data() + at_, more);
        at_ += more;
        m_cp = m_bufp;
        m_endp = m_bufp + left + more;
    }
};

/// Set by $finish of the module that runs now. A library has one.
inline bool hasFinished = false;

/// Pins has the pins of the module, and gives them to the model and back.
template <class Pins, class Model>
class VerilogBlock : public Pins {
public:
    VerilogBlock() : context_(std::make_unique<VerilatedContext>()), model_(std::make_unique<Model>(context_.get())) {}

    /// A copy is only kept to go back to, so it is no more than the state.
    VerilogBlock(const VerilogBlock& other) : Pins(other), finished_(other.finished_)
    {
        StateWriter writer(state_);
        writer << *other.model_;
    }

    VerilogBlock& operator=(const VerilogBlock& saved)
    {
        Pins::operator=(saved);
        finished_ = saved.finished_;
        StateReader reader(saved.state_);
        reader >> *model_;
        return *this;
    }

    ~VerilogBlock() override
    {
        if (model_) {
            model_->final();
            std::fflush(stdout);
        }
    }

    void start() override { run(); }
    void changed() override { run(); }

private:
    std::unique_ptr<VerilatedContext> context_;
    std::unique_ptr<Model> model_;
    Bytes state_;
    bool finished_ = false;

    void run()
    {
        if (finished_) {
            return;
        }

        context_->time(static_cast<std::uint64_t>(std::llround(this->time() * std::pow(10.0, -context_->timeprecision()))));
        hasFinished = false;
        this->toModel(*model_);
        model_->eval();
        this->fromModel(*model_);
        finished_ = hasFinished;
    }
};

[[noreturn]] inline void failAt(const char* what, const char* file, int line, const std::string& more)
{
    std::fflush(stdout);
    const std::string name = file ? file : "";
    fail((what + (name.empty() ? "" : " in " + (name.rfind("./", 0) == 0 ? name.substr(2) : name) + ", line " + std::to_string(line)) + more).c_str());
}

}  // namespace melange

// What the library of Verilator calls, instead of ending the simulator itself.
void vl_finish(const char*, int, const char*) { melange::hasFinished = true; }
void vl_stop(const char* file, int line, const char*) { melange::failAt("stopped", file, line, ", by $stop, $fatal or an assertion"); }
void vl_fatal(const char* file, int line, const char*, const char* message) { melange::failAt("failed", file, line, std::string(": ") + (message ? message : "")); }
