using System.Text.Json;

namespace Melange.Core.Tests;

public class ObjectIdTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void String_form_round_trips()
    {
        var id = ObjectId.NewId();
        var text = id.ToString();

        Assert.Equal(ObjectId.Length, text.Length);
        Assert.Equal(id, ObjectId.Parse(text));
        Assert.Equal(id, ObjectId.Parse(text.ToLowerInvariant()));
    }

    [Fact]
    public void Known_value_matches_the_ULID_spec_encoding()
    {
        // From the spec: the maximum ULID.
        var max = ObjectId.Parse("7ZZZZZZZZZZZZZZZZZZZZZZZZZ");
        Assert.Equal("7ZZZZZZZZZZZZZZZZZZZZZZZZZ", max.ToString());
        Assert.Equal("00000000000000000000000000", ObjectId.Empty.ToString());
    }

    [Fact]
    public void Timestamp_is_encoded_in_the_first_ten_characters()
    {
        var id = new ObjectIdGenerator(new FixedTime(Start)).Next();

        Assert.Equal(Start, id.Timestamp);
        // 1797501600000 ms in Crockford base32 is 01MA1Q3G80; the rest is random.
        Assert.StartsWith("01MA1Q3G80", id.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Json_round_trips_as_a_string_and_as_a_dictionary_key()
    {
        var id = ObjectId.NewId();
        var json = JsonSerializer.Serialize(new Dictionary<ObjectId, ObjectId> { [id] = id });

        Assert.Equal($$"""{"{{id}}":"{{id}}"}""", json);
        var back = JsonSerializer.Deserialize<Dictionary<ObjectId, ObjectId>>(json)!;
        Assert.Equal(id, back[id]);
    }

    [Fact]
    public void Invalid_json_value_throws_a_json_exception()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ObjectId>("\"not-an-id\""));
    }

    [Theory]
    [InlineData("")]
    [InlineData("01KPKDAX00")]
    [InlineData("01KPKDAX0000000000000000000")] // 27 characters
    [InlineData("8ZZZZZZZZZZZZZZZZZZZZZZZZZ")] // overflows 128 bits
    [InlineData("01KPKDAX00000000000000000U")] // U is not in the alphabet
    [InlineData("01KPKDAX00000000000000000-")]
    public void Invalid_strings_do_not_parse(string text)
    {
        Assert.False(ObjectId.TryParse(text, out _));
    }

    [Fact]
    public void Ids_sort_by_creation_time()
    {
        var time = new FixedTime(Start);
        var generator = new ObjectIdGenerator(time);

        var ids = new List<ObjectId>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add(generator.Next());
            time.Now += TimeSpan.FromMilliseconds(1);
        }

        Assert.Equal(ids, ids.OrderBy(id => id.ToString(), StringComparer.Ordinal));
        Assert.Equal(ids, ids.Order());
    }

    [Fact]
    public void Ids_made_in_the_same_millisecond_still_increase()
    {
        var generator = new ObjectIdGenerator(new FixedTime(Start));

        var ids = Enumerable.Range(0, 1000).Select(_ => generator.Next()).ToList();

        Assert.Equal(ids, ids.Order());
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.All(ids, id => Assert.Equal(Start, id.Timestamp));
    }

    [Fact]
    public void Ids_increase_when_the_clock_goes_back()
    {
        var time = new FixedTime(Start);
        var generator = new ObjectIdGenerator(time);

        var first = generator.Next();
        time.Now -= TimeSpan.FromSeconds(5);
        var second = generator.Next();

        Assert.True(second > first);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
