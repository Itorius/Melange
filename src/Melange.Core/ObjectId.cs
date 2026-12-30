using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Melange.Core;

/// <summary>
/// The identity of a document object: a ULID (https://github.com/ulid/spec). It is a 48-bit
/// millisecond timestamp followed by 80 random bits, written as 26 Crockford base32 characters.
/// Ids made later sort after ids made earlier, also within the same millisecond.
/// </summary>
[JsonConverter(typeof(ObjectIdJsonConverter))]
public readonly struct ObjectId : IEquatable<ObjectId>, IComparable<ObjectId>, ISpanParsable<ObjectId>
{
    /// <summary>Length of the string form.</summary>
    public const int Length = 26;

    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    private static readonly ObjectIdGenerator Shared = new(TimeProvider.System);

    private readonly UInt128 _value;

    private ObjectId(UInt128 value) => _value = value;

    /// <summary>The all-zero id, which is never generated.</summary>
    public static ObjectId Empty => default;

    public bool IsEmpty => _value == UInt128.Zero;

    /// <summary>Milliseconds since the Unix epoch at which the id was made.</summary>
    public long TimestampMilliseconds => (long)(ulong)(_value >> 80);

    public DateTimeOffset Timestamp => DateTimeOffset.FromUnixTimeMilliseconds(TimestampMilliseconds);

    /// <summary>A new id, greater than every id this process made before.</summary>
    public static ObjectId NewId() => Shared.Next();

    /// <summary>
    /// The id of something that is known by its name instead of an id of its own, such as a parameter: the same name always gives
    /// the same id. Such ids do not sort by time.
    /// </summary>
    public static ObjectId FromName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new(BinaryPrimitives.ReadUInt128BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(name))));
    }

    internal static ObjectId FromParts(long timestampMilliseconds, UInt128 random) =>
        new(((UInt128)(ulong)timestampMilliseconds << 80) | (random & RandomMask));

    internal static UInt128 RandomMask => (UInt128.One << 80) - 1;

    internal UInt128 Value => _value;

    internal static ObjectId FromValue(UInt128 value) => new(value);

    public override string ToString()
    {
        return string.Create(Length, _value, static (chars, value) =>
        {
            for (var i = Length - 1; i >= 0; i--)
            {
                chars[i] = Alphabet[(int)(value & 31)];
                value >>= 5;
            }
        });
    }

    public static ObjectId Parse(string s) => Parse(s, null);

    public static ObjectId Parse(string s, IFormatProvider? provider)
    {
        ArgumentNullException.ThrowIfNull(s);
        return Parse(s.AsSpan(), provider);
    }

    public static ObjectId Parse(ReadOnlySpan<char> s, IFormatProvider? provider) =>
        TryParse(s, provider, out var id) ? id : throw new FormatException($"'{s}' is not a valid object id.");

    public static bool TryParse([NotNullWhen(true)] string? s, out ObjectId result) => TryParse(s, null, out result);

    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out ObjectId result) =>
        TryParse(s.AsSpan(), provider, out result);

    /// <summary>Parses the 26-character form, ignoring case. The first character is at most '7'.</summary>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out ObjectId result)
    {
        result = default;
        if (s.Length != Length || Decode(s[0]) is not (>= 0 and <= 7))
        {
            return false;
        }

        UInt128 value = 0;
        foreach (var c in s)
        {
            var digit = Decode(c);
            if (digit < 0)
            {
                return false;
            }

            value = (value << 5) | (uint)digit;
        }

        result = new ObjectId(value);
        return true;
    }

    private static int Decode(char c) => Alphabet.IndexOf(char.ToUpperInvariant(c), StringComparison.Ordinal);

    public bool Equals(ObjectId other) => _value == other._value;

    public override bool Equals(object? obj) => obj is ObjectId other && Equals(other);

    public override int GetHashCode() => _value.GetHashCode();

    public int CompareTo(ObjectId other) => _value.CompareTo(other._value);

    public static bool operator ==(ObjectId left, ObjectId right) => left.Equals(right);

    public static bool operator !=(ObjectId left, ObjectId right) => !left.Equals(right);

    public static bool operator <(ObjectId left, ObjectId right) => left._value < right._value;

    public static bool operator >(ObjectId left, ObjectId right) => left._value > right._value;

    public static bool operator <=(ObjectId left, ObjectId right) => left._value <= right._value;

    public static bool operator >=(ObjectId left, ObjectId right) => left._value >= right._value;
}

/// <summary>
/// Makes <see cref="ObjectId"/>s that increase strictly: an id made in the same millisecond as
/// the previous one (or after the clock went back) is the previous id plus one.
/// </summary>
/// <remarks>
/// If the 80 random bits are all ones (odds of 2^-80), the increment carries into the timestamp,
/// which moves 1 ms ahead. The ULID spec would fail instead; carrying keeps ids ordered and
/// generation infallible, which matters more here.
/// </remarks>
public sealed class ObjectIdGenerator(TimeProvider timeProvider)
{
    private readonly Lock _lock = new();
    private UInt128 _last;

    public ObjectId Next()
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);
        var random = new UInt128(BitConverter.ToUInt64(bytes), BitConverter.ToUInt64(bytes[8..]));
        var candidate = ObjectId.FromParts(timeProvider.GetUtcNow().ToUnixTimeMilliseconds(), random).Value;

        lock (_lock)
        {
            _last = candidate > _last ? candidate : _last + 1;
            return ObjectId.FromValue(_last);
        }
    }
}

/// <summary>Writes an <see cref="ObjectId"/> as its JSON string form.</summary>
public sealed class ObjectIdJsonConverter : JsonConverter<ObjectId>
{
    public override ObjectId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.GetString();
        return ObjectId.TryParse(text, out var id) ? id : throw new JsonException($"'{text}' is not a valid object id.");
    }

    public override void Write(Utf8JsonWriter writer, ObjectId value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.ToString());
    }

    public override ObjectId ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        Read(ref reader, typeToConvert, options);

    public override void WriteAsPropertyName(Utf8JsonWriter writer, ObjectId value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WritePropertyName(value.ToString());
    }
}
