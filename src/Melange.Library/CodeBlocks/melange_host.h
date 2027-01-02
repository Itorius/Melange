// Connects a block to ngspice: what its model d_cosim calls in a library. Only what ngspice 42 and the later versions have in common is used.
#pragma once

#include "melange.h"

#include <algorithm>
#include <array>
#include <cmath>
#include <csignal>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <exception>
#include <fstream>
#include <memory>
#include <string>
#include <type_traits>
#include <vector>

#ifdef _WIN32
#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#define MELANGE_EXPORT extern "C" __declspec(dllexport)
#else
#include <dlfcn.h>
#include <unistd.h>
#define MELANGE_EXPORT extern "C" __attribute__((visibility("default")))
#endif

namespace melange {

// As in ngspice/cosim.h and ngspice/miftypes.h.
struct DigitalValue {
    int state;  // 0, 1, or 2 for unknown
    int strength;
};

struct CosimInfo {
    unsigned int in_count;
    unsigned int out_count;
    unsigned int inout_count;
    void (*cleanup)(CosimInfo*);
    void (*step)(CosimInfo*);
    void (*in_fn)(CosimInfo*, unsigned int, DigitalValue*);
    void (*out_fn)(CosimInfo*, unsigned int, DigitalValue*);
    void* handle;
    volatile double vtime;
    int method;

    // Not in ngspice 42.
    unsigned int lib_argc;
    unsigned int sim_argc;
    const char* const* lib_argv;
    const char* const* sim_argv;
};

constexpr int afterInput = 1;

/// Reaches into the types of melange.h. The widths are given, so that one Melange read wrong does not compile.
struct Access {
    template <int Width> static void set(InputBus<Width>& pin, std::uint64_t value, bool& isNew)
    {
        pin.now_ = value;
        isNew |= pin.changed();
    }

    template <int Width> static void settle(InputBus<Width>& pin) { pin.before_ = pin.now_; }
    template <int Width> static std::uint64_t get(const OutputBus<Width>& pin) { return pin.now_; }
    static void set(Parameter& parameter, double value) { parameter.value_ = value; }
    static double wakeOf(const Block& block) { return block.wake_; }
    static void begin(Block& block, double time) { block.time_ = time; }
    static void clearWake(Block& block) { block.wake_ = Block::never; }
};

/// The block whose code runs now, for the message when it crashes.
inline const char* running = nullptr;

/// Ends the simulator with a message, in the file that Melange asks for: on Windows, what a library prints does not arrive.
[[noreturn]] inline void fail(const char* what, const char* name = running)
{
    const auto path = std::getenv("MELANGE_CODE_ERROR");
    const auto file = path ? std::fopen(path, "w") : nullptr;
    std::fprintf(file ? file : stderr, "melange: code block %s %s\n", name ? name : "?", what);
    std::fflush(file ? file : stderr);
    std::_Exit(70);
}

/// What handled each signal before: the library of another block, which knows whether its code runs.
inline void (*before[NSIG])(int) = {};

inline void crashed(int signal)
{
    if (running) {
        fail(signal == SIGFPE ? "divided by zero" : signal == SIGABRT ? "called abort" : signal == SIGILL ? "has undefined behavior" : "used memory that is not its own");
    }

    if (before[signal] != SIG_DFL && before[signal] != SIG_IGN && before[signal] != SIG_ERR) {
        before[signal](signal);
        return;
    }

    std::signal(signal, SIG_DFL);
    std::raise(signal);
}

#ifdef _WIN32
/// Windows has no signals for these, and the C library makes them only in programs of its own.
inline LONG CALLBACK crashedOnWindows(EXCEPTION_POINTERS* exception)
{
    if (running) {
        switch (exception->ExceptionRecord->ExceptionCode) {
        case EXCEPTION_ACCESS_VIOLATION: fail("used memory that is not its own");
        case EXCEPTION_INT_DIVIDE_BY_ZERO: fail("divided by zero");
        case EXCEPTION_ILLEGAL_INSTRUCTION: fail("has undefined behavior");
        case EXCEPTION_STACK_OVERFLOW: fail("called itself too often");
        }
    }

    return EXCEPTION_CONTINUE_SEARCH;
}

inline void* handler = nullptr;
#endif

/// A library has one block, and ngspice closes it at the end.
inline void watch()
{
    for (auto signal : {SIGSEGV, SIGFPE, SIGILL, SIGABRT}) {
        before[signal] = std::signal(signal, crashed);
    }

#ifdef _WIN32
    handler = AddVectoredExceptionHandler(1, crashedOnWindows);
#endif
}

inline void unwatch()
{
#ifdef _WIN32
    if (handler) {
        RemoveVectoredExceptionHandler(handler);
        handler = nullptr;
    }
#endif
}

/// One block of the circuit. Pins is what Melange writes for its source: which net is which bit of which pin.
template <class Pins>
class Host {
    using T = typename Pins::Block;

public:
    static void setup(CosimInfo* info, const std::string& settings)
    {
        info->in_count = Pins::inputBits;
        info->out_count = Pins::outputBits;
        info->inout_count = 0;
        info->method = afterInput;
        info->in_fn = [](CosimInfo* i, unsigned int bit, DigitalValue* value) { of(i).input(i->vtime, bit, value->state == 1); };
        info->step = [](CosimInfo* i) { of(i).step(i); };
        info->cleanup = [](CosimInfo* i) {
            delete static_cast<Host*>(i->handle);
            unwatch();
        };
        watch();
        info->handle = new Host(info, settings);
    }

private:
    struct Event {
        double time;
        unsigned int bit;
        bool value;
    };

    struct Saved {
        double time;  // Of the event that comes after it.
        std::unique_ptr<T> block;
        std::array<std::uint64_t, Pins::inputs + 1> pins;
    };

    static constexpr bool canGoBack = std::is_copy_constructible_v<T> && std::is_copy_assignable_v<T>;
    static constexpr std::size_t maxSaved = 16;

    std::string name_;
    std::unique_ptr<T> block_;
    std::array<std::uint64_t, Pins::inputs + 1> pins_{};
    std::array<std::uint64_t, Pins::outputs + 1> sent_{};
    std::deque<Event> events_;
    std::deque<Saved> saved_;
    double now_ = 0;
    bool started_ = false;

    static Host& of(CosimInfo* info) { return *static_cast<Host*>(info->handle); }

    Host(CosimInfo* info, const std::string& settings)
    {
        // The name of the block, and the value of each parameter: nothing for the one in the source, and a star for one that only ngspice knows,
        // which is an argument then.
        std::ifstream file(settings);
        std::getline(file, name_);
        guarded([&] { block_ = std::make_unique<T>(); });
        unsigned int argument = 0;
        std::string line;
        for (unsigned int i = 0; i < Pins::parameters && std::getline(file, line); i++) {
            if (line == "*" && argument < info->sim_argc) {
                line = info->sim_argv[argument++];
            }

            if (!line.empty()) {
                Pins::setParameter(*block_, i, std::strtod(line.c_str(), nullptr));
            }
        }
    }

    template <class F> void guarded(F&& code)
    {
        running = name_.c_str();
        try {
            code();
        } catch (const std::exception& e) {
            fail((std::string("threw an exception: ") + e.what()).c_str());
        } catch (...) {
            fail("threw an exception");
        }

        running = nullptr;
    }

    void input(double time, unsigned int bit, bool value) { events_.push_back({time, bit, value}); }

    /// Runs the block up to info->vtime. ngspice wants to know of an output at once, so it ends with the first one, and vtime is its time then.
    void step(CosimInfo* info)
    {
        const double end = info->vtime;
        goBackTo(end);

        // What ngspice took back, and tells again when it happens all the same.
        while (!events_.empty() && events_.back().time > end) {
            events_.pop_back();
        }

        if (!started_) {
            started_ = true;
            takeInputs(0);
            Pins::settle(*block_);
            run(0, [&] { block_->start(); });
            if (send(info, 0)) {
                return;
            }
        }

        for (;;) {
            const double input = events_.empty() ? INFINITY : events_.front().time;
            const double wake = std::max(Access::wakeOf(*block_), now_);
            const double next = std::min(input, wake);
            if (next > end) {
                break;
            }

            save(next);
            if (wake <= input) {
                Access::clearWake(*block_);
                run(next, [&] { block_->wake(); });
            } else if (takeInputs(next)) {
                run(next, [&] { block_->changed(); });
                Pins::settle(*block_);
            }

            if (send(info, next)) {
                return;
            }
        }
    }

    template <class F> void run(double time, F&& code)
    {
        now_ = time;
        Access::begin(*block_, time);
        guarded(code);
    }

    /// Gives the block its inputs up to a time; false when they are as before.
    bool takeInputs(double time)
    {
        for (; !events_.empty() && events_.front().time <= time; events_.pop_front()) {
            auto& pin = pins_[Pins::inputOf[events_.front().bit]];
            const auto mask = std::uint64_t{1} << Pins::inputPlaceOf[events_.front().bit];
            pin = events_.front().value ? pin | mask : pin & ~mask;
        }

        return Pins::setInputs(*block_, pins_.data());
    }

    bool send(CosimInfo* info, double time)
    {
        std::uint64_t outputs[Pins::outputs + 1] = {};
        Pins::getOutputs(*block_, outputs);
        bool isNew = false;
        for (unsigned int bit = 0; bit < Pins::outputBits; bit++) {
            auto& sent = sent_[Pins::outputOf[bit]];
            const auto mask = std::uint64_t{1} << Pins::outputPlaceOf[bit];
            const auto value = outputs[Pins::outputOf[bit]] & mask;
            if ((sent & mask) != value) {
                if (!isNew) {
                    info->vtime = time;
                    isNew = true;
                }

                DigitalValue digital{value ? 1 : 0, 0};
                info->out_fn(info, bit, &digital);
                sent = (sent & ~mask) | value;
            }
        }

        return isNew;
    }

    // Another part can have ngspice repeat a step, and then this block has run too far. So its state is kept from before each event.
    void save(double time)
    {
        if constexpr (canGoBack) {
            saved_.push_back({time, std::make_unique<T>(*block_), pins_});
            if (saved_.size() > maxSaved) {
                saved_.pop_front();
            }
        }
    }

    void goBackTo(double time)
    {
        if constexpr (canGoBack) {
            while (!saved_.empty() && saved_.back().time > time) {
                *block_ = *saved_.back().block;
                pins_ = saved_.back().pins;
                now_ = std::min(now_, time);
                saved_.pop_back();
            }
        }
    }
};

using Setup = void (*)(CosimInfo*, const char*);

/// The path of this library, which ngspice opens in the folder of the run.
inline std::string ownPath()
{
#ifdef _WIN32
    HMODULE library = nullptr;
    char path[MAX_PATH] = {};
    GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, reinterpret_cast<LPCSTR>(&running), &library);
    GetModuleFileNameA(library, path, MAX_PATH);
    return std::strrchr(path, '\\') ? std::string(".") + std::strrchr(path, '\\') : path;
#else
    Dl_info info{};
    return dladdr(reinterpret_cast<const void*>(&running), &info) ? info.dli_fname : "";
#endif
}

/// Opens another library and gives its function that does what Cosim_setup does; null when that fails.
inline Setup open(const std::string& path)
{
#ifdef _WIN32
    const auto library = LoadLibraryA(path.c_str());
    return library ? reinterpret_cast<Setup>(reinterpret_cast<void*>(GetProcAddress(library, "Melange_setup"))) : nullptr;
#else
    const auto library = dlopen(path.c_str(), RTLD_NOW | RTLD_LOCAL);
    return library ? reinterpret_cast<Setup>(dlsym(library, "Melange_setup")) : nullptr;
#endif
}

/// Several simulators can work in one folder.
inline unsigned long processId()
{
#ifdef _WIN32
    return GetCurrentProcessId();
#else
    return static_cast<unsigned long>(getpid());
#endif
}

/// A block on a sheet that is used several times is several blocks with one library. Each gets a copy, so that they do not share static variables.
inline void setupOnce(CosimInfo* info, Setup own)
{
    static int uses = 0;
    const auto path = ownPath();
    const auto settings = path + ".txt";
    if (uses++ == 0) {
        own(info, settings.c_str());
        return;
    }

    const auto copy = path + "." + std::to_string(processId()) + "." + std::to_string(uses) + ".so";
    std::ofstream(copy, std::ios::binary) << std::ifstream(path, std::ios::binary).rdbuf();
    if (const auto setup = open(copy)) {
        setup(info, settings.c_str());
    } else {
        fail("could not be loaded a second time", path.c_str());
    }
}

}  // namespace melange

#define MELANGE_BLOCK(Pins)                                                                                                       \
    MELANGE_EXPORT void Melange_setup(melange::CosimInfo* info, const char* settings) { melange::Host<Pins>::setup(info, settings); } \
    MELANGE_EXPORT void Cosim_setup(melange::CosimInfo* info) { melange::setupOnce(info, Melange_setup); }
