using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text;
using Melange.Library.VerilogA;

namespace Melange.Simulation.VerilogA;

/// <summary>A compiled model: a library of native code that ngspice loads.</summary>
/// <param name="Os">The system it is for.</param>
/// <param name="Architecture">The processor it is for; null for one that no simulator runs on.</param>
/// <param name="Version">The version of the interface it was compiled for.</param>
/// <param name="Modules">What is in it. Empty for a file of macOS, which Melange does not look into.</param>
public sealed record OsdiFile(HostOs Os, Architecture? Architecture, Version Version, ImmutableArray<VerilogAModule> Modules)
{
    public const string Extension = ".osdi";

    private const int MaxModules = 1000;
    private const int MaxItems = 100_000;

    /// <summary>Whether it is for the system that Melange runs on.</summary>
    public bool IsForThisComputer => Os == HostEnvironment.Current.Os && Architecture == RuntimeInformation.ProcessArchitecture;

    /// <summary>The system and processor it is for, such as <c>Windows on x64</c>.</summary>
    public string Platform => PlatformName(Os, Architecture);

    public static string PlatformName(HostOs os, Architecture? architecture) =>
        $"{os switch { HostOs.Windows => "Windows", HostOs.MacOS => "macOS", _ => "Linux" }} on {architecture?.ToString().ToLowerInvariant() ?? "another processor"}";

    /// <summary>
    /// Reads what a file says about itself. It only reads the bytes: none of the code in it runs.
    /// </summary>
    /// <exception cref="InvalidDataException">It is not a compiled model; the message ends a sentence about the file.</exception>
    public static OsdiFile Read(ReadOnlyMemory<byte> content)
    {
        try
        {
            var bytes = content.Span;
            if (bytes.Length > 64 && bytes[..4].SequenceEqual("\u007fELF"u8))
            {
                return Read(new ElfImage(content));
            }

            if (bytes.Length > 64 && bytes[..2].SequenceEqual("MZ"u8))
            {
                return Read(new PeImage(content));
            }

            if (bytes.Length > 64 && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == 0xFEEDFACF)
            {
                return new OsdiFile(HostOs.MacOS, BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]) switch
                {
                    0x01000007 => System.Runtime.InteropServices.Architecture.X64,
                    0x0100000C => System.Runtime.InteropServices.Architecture.Arm64,
                    _ => null,
                }, new Version(0, 0), []);
            }
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException("it is damaged", e);
        }

        throw new InvalidDataException("it is not a compiled model");
    }

    private static OsdiFile Read(Image image)
    {
        if (image.Find("OSDI_VERSION_MAJOR") is not { } major || image.Find("OSDI_VERSION_MINOR") is not { } minor
            || image.Find("OSDI_NUM_DESCRIPTORS") is not { } count || image.Find("OSDI_DESCRIPTORS") is not { } descriptors)
        {
            throw new InvalidDataException("it is not a compiled model");
        }

        var version = new Version((int)Math.Min(image.UInt32(major), 1000), (int)Math.Min(image.UInt32(minor), 1000));

        // From 0.4 on the file says how long a descriptor is; the fields read here are in the same place in all versions.
        var size = image.Find("OSDI_DESCRIPTOR_SIZE") is { } stated ? image.UInt32(stated) : 240;
        var modules = ImmutableArray.CreateBuilder<VerilogAModule>();
        for (var i = 0u; i < Limited(image.UInt32(count), MaxModules); i++)
        {
            modules.Add(Module(image, descriptors + (i * size)));
        }

        return new OsdiFile(image.Os, image.Architecture, version, modules.ToImmutable());
    }

    private static VerilogAModule Module(Image image, ulong at)
    {
        const int NodeSize = 48;
        const int ParameterSize = 40;
        const uint TypeMask = 3;
        const int KindShift = 30;

        var nodes = image.Pointer(at + 16);
        var ports = Enumerable.Range(0, (int)Limited(image.UInt32(at + 12), MaxItems)).Select(i => image.Text(image.Pointer(nodes + ((ulong)i * NodeSize)))).ToImmutableArray();
        var parameters = ImmutableArray.CreateBuilder<VerilogAParameter>();
        var lists = ImmutableArray.CreateBuilder<string>();
        var first = image.Pointer(at + 88);

        // The calculated values of a module follow its parameters.
        for (var i = 0u; i < Limited(image.UInt32(at + 76), MaxItems); i++)
        {
            var parameter = first + (i * ParameterSize);
            var name = image.Text(image.Pointer(image.Pointer(parameter)));
            var flags = image.UInt32(parameter + 32);
            if (image.UInt32(parameter + 36) > 0)
            {
                lists.Add(name);
            }

            // ngspice has the number of parallel parts as m.
            else if (VerilogAModel.IsName(name) && !parameters.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                parameters.Add(new VerilogAParameter(
                    name,
                    (flags & TypeMask) switch { 1 => VerilogAType.Integer, 2 => VerilogAType.Text, _ => VerilogAType.Real },
                    null,
                    image.Text(image.Pointer(parameter + 16)),
                    image.Text(image.Pointer(parameter + 24)),
                    flags >> KindShift == 1));
            }
        }

        var module = image.Text(image.Pointer(at));
        return new VerilogAModule(module, ports, parameters.ToImmutable(), "")
        {
            Lists = lists.ToImmutable(),
            Problem = !VerilogAModel.IsName(module) ? "has a name that a simulator can't take" : ports.IsEmpty ? "has no pins" : null,
        };
    }

    private static uint Limited(uint count, uint limit) => count <= limit ? count : throw new InvalidDataException("it is damaged");

    /// <summary>The bytes of a library as they are in memory once loaded.</summary>
    private abstract class Image(ReadOnlyMemory<byte> content)
    {
        private const int MaxText = 10_000;

        public abstract HostOs Os { get; }

        public Architecture? Architecture { get; protected init; }

        protected ReadOnlySpan<byte> Bytes => content.Span;

        /// <summary>The address of an exported name; null when there is none.</summary>
        public abstract ulong? Find(string symbol);

        /// <summary>The address a pointer has after loading, relative to the library; 0 for null.</summary>
        public abstract ulong Pointer(ulong address);

        /// <summary>Where in the file the byte of an address is.</summary>
        protected abstract int OffsetOf(ulong address);

        public uint UInt32(ulong address) => UInt32At(OffsetOf(address));

        public string Text(ulong address) => address == 0 ? "" : TextAt(OffsetOf(address));

        protected string TextAt(int offset)
        {
            var bytes = Bytes[offset..];
            var end = bytes[..Math.Min(bytes.Length, MaxText)].IndexOf((byte)0);
            return end < 0 ? throw new InvalidDataException("it is damaged") : Encoding.UTF8.GetString(bytes[..end]);
        }

        protected ushort UInt16At(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(Bytes[offset..]);

        protected uint UInt32At(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(Bytes[offset..]);

        protected ulong UInt64At(int offset) => BinaryPrimitives.ReadUInt64LittleEndian(Bytes[offset..]);
    }

    /// <summary>A shared library of Linux, whose pointers are in a table for the loader.</summary>
    private sealed class ElfImage : Image
    {
        private readonly List<(ulong Address, ulong Size, ulong Offset)> _segments = [];
        private readonly Dictionary<string, ulong> _symbols = new(StringComparer.Ordinal);
        private readonly Dictionary<ulong, ulong> _pointers = [];

        public ElfImage(ReadOnlyMemory<byte> content)
            : base(content)
        {
            // 64 bits, little end first.
            if (Bytes[4] != 2 || Bytes[5] != 1)
            {
                return;
            }

            Architecture = UInt16At(18) switch { 62 => System.Runtime.InteropServices.Architecture.X64, 183 => System.Runtime.InteropServices.Architecture.Arm64, _ => null };
            var programs = checked((int)UInt64At(32));
            for (var i = 0; i < UInt16At(56); i++)
            {
                var at = programs + (i * UInt16At(54));
                if (UInt32At(at) == 1)
                {
                    _segments.Add((UInt64At(at + 16), UInt64At(at + 32), UInt64At(at + 8)));
                }
            }

            var sections = checked((int)UInt64At(40));
            var (size, count) = (UInt16At(58), UInt16At(60));
            var addresses = new List<ulong>();
            for (var i = 0; i < count; i++)
            {
                var at = sections + (i * size);
                if (UInt32At(at + 4) == 11)
                {
                    var texts = checked((int)UInt64At(sections + (checked((int)UInt32At(at + 40)) * size) + 24));
                    foreach (var symbol in Entries(at, 24))
                    {
                        addresses.Add(UInt64At(symbol + 8));
                        if (UInt16At(symbol + 6) != 0)
                        {
                            _symbols.TryAdd(TextAt(texts + checked((int)UInt32At(symbol))), UInt64At(symbol + 8));
                        }
                    }
                }
            }

            for (var i = 0; i < count; i++)
            {
                var at = sections + (i * size);
                if (UInt32At(at + 4) != 4)
                {
                    continue;
                }

                foreach (var entry in Entries(at, 24))
                {
                    // Relative to the library, or to one of its own symbols.
                    var symbol = checked((int)UInt32At(entry + 12));
                    _pointers[UInt64At(entry)] = UInt64At(entry + 16) + (symbol > 0 && symbol < addresses.Count ? addresses[symbol] : 0);
                }
            }

            IEnumerable<int> Entries(int section, int length)
            {
                var start = checked((int)UInt64At(section + 24));
                return Enumerable.Range(0, checked((int)(UInt64At(section + 32) / (ulong)length))).Select(i => start + (i * length));
            }
        }

        public override HostOs Os => HostOs.Linux;

        public override ulong? Find(string symbol) => _symbols.TryGetValue(symbol, out var address) ? address : null;

        public override ulong Pointer(ulong address) => _pointers.TryGetValue(address, out var target) ? target : UInt64At(OffsetOf(address));

        protected override int OffsetOf(ulong address) =>
            _segments.Find(s => address >= s.Address && address - s.Address < s.Size) is { Size: > 0 } segment
                ? checked((int)(address - segment.Address + segment.Offset))
                : throw new InvalidDataException("it is damaged");
    }

    /// <summary>A DLL, whose pointers count from the address it would like to have.</summary>
    private sealed class PeImage : Image
    {
        private readonly List<(uint Address, uint Size, uint Offset)> _sections = [];
        private readonly Dictionary<string, ulong> _symbols = new(StringComparer.Ordinal);
        private readonly ulong _base;

        public PeImage(ReadOnlyMemory<byte> content)
            : base(content)
        {
            var header = checked((int)UInt32At(60));
            if (UInt32At(header) != 0x4550)
            {
                throw new InvalidDataException("it is not a compiled model");
            }

            Architecture = UInt16At(header + 4) switch { 0x8664 => System.Runtime.InteropServices.Architecture.X64, 0xAA64 => System.Runtime.InteropServices.Architecture.Arm64, _ => null };
            var optional = header + 24;
            if (UInt16At(optional) != 0x20B)
            {
                return;
            }

            _base = UInt64At(optional + 24);
            var table = optional + UInt16At(header + 20);
            for (var i = 0; i < UInt16At(header + 6); i++)
            {
                var at = table + (i * 40);
                _sections.Add((UInt32At(at + 12), UInt32At(at + 16), UInt32At(at + 20)));
            }

            if (UInt32At(optional + 108) == 0 || UInt32At(optional + 112) is not (> 0 and var exports))
            {
                return;
            }

            var directory = OffsetOf(exports);
            var (functions, names, ordinals) = (OffsetOf(UInt32At(directory + 28)), OffsetOf(UInt32At(directory + 32)), OffsetOf(UInt32At(directory + 36)));
            for (var i = 0; i < Limited(UInt32At(directory + 24), MaxItems); i++)
            {
                _symbols.TryAdd(TextAt(OffsetOf(UInt32At(names + (i * 4)))), UInt32At(functions + (UInt16At(ordinals + (i * 2)) * 4)));
            }
        }

        public override HostOs Os => HostOs.Windows;

        public override ulong? Find(string symbol) => _symbols.TryGetValue(symbol, out var address) ? address : null;

        public override ulong Pointer(ulong address) => UInt64At(OffsetOf(address)) is > 0 and var target ? target - _base : 0;

        protected override int OffsetOf(ulong address) =>
            _sections.Find(s => address >= s.Address && address - s.Address < s.Size) is { Size: > 0 } section
                ? checked((int)(address - section.Address + section.Offset))
                : throw new InvalidDataException("it is damaged");
    }
}
