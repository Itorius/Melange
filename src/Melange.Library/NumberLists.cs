namespace Melange.Library;

/// <summary>Values that are several numbers separated by spaces (<see cref="ParameterKind.NumberList"/>).</summary>
public static class NumberLists
{
    /// <summary>The numbers and expressions of a list. Spaces inside braces do not separate: <c>1 {2 * k}</c> is two values.</summary>
    public static List<string> Split(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var items = new List<string>();
        var (start, depth) = (0, 0);
        for (var i = 0; i <= value.Length; i++)
        {
            if (i == value.Length || (depth <= 0 && value[i] == ' '))
            {
                if (i > start)
                {
                    items.Add(value[start..i]);
                }

                start = i + 1;
            }
            else
            {
                depth += value[i] switch { '{' => 1, '}' => -1, _ => 0 };
            }
        }

        return items;
    }
}
