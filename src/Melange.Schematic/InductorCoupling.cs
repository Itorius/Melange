using System.Collections.Immutable;
using Melange.Core;
using Melange.Core.Units;

namespace Melange.Schematic;

/// <summary>
/// Mutual inductance between inductors of one sheet, as between the windings of a transformer: every two of them are coupled by
/// the same coefficient k, so that M = k√(L1·L2). It becomes a <c>K</c> line in the netlist. The dotted end of a winding is its first pin.
/// Two are equal when they have the same id, name, inductors (in order) and coefficient.
/// </summary>
/// <param name="Id">Identifies the coupling, also in diagnostics.</param>
/// <param name="Name">Its name in the netlist, such as <c>K1</c>.</param>
/// <param name="Inductors">The ids of the inductors, so that renaming one changes nothing here.</param>
/// <param name="Coefficient">A number from -1 to 1 in Melange's notation, or an expression in braces.</param>
public sealed record InductorCoupling(ObjectId Id, string Name, ImmutableArray<ObjectId> Inductors, string Coefficient)
{
    /// <summary>What the name of a coupling starts with, in SPICE too.</summary>
    public const string Prefix = "K";

    /// <summary>The coefficient, or null when it is an expression or no number.</summary>
    public double? Number => EngineeringNotation.TryParse(Coefficient, out var value, out _) && !value.IsExpression ? value.Number : null;

    /// <summary>The coefficient as simulators read it, which is as it is written where they can.</summary>
    public string SpiceCoefficient => new SheetParameter("k", Coefficient).SpiceValue;

    /// <summary>Why this cannot be a coupling, as a sentence; null when it can.</summary>
    public string? Problem
    {
        get
        {
            if (!Name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || !Name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            {
                return $"'{Name}' cannot be the name of a coupling; it starts with K and has letters, digits and _.";
            }

            if (Inductors.IsDefault || Inductors.Distinct().Count() < 2)
            {
                return "A coupling needs two different inductors.";
            }

            if (Inductors.Distinct().Count() < Inductors.Length)
            {
                return "An inductor cannot be coupled to itself.";
            }

            return CoefficientProblem(Coefficient, Inductors.Length);
        }
    }

    /// <summary>Why <paramref name="text"/> cannot be the coefficient between <paramref name="count"/> inductors; null when it can.</summary>
    public static string? CoefficientProblem(string text, int count)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "The coupling needs a coefficient.";
        }

        if (text.Any(char.IsControl) || !EngineeringNotation.TryParse(text, out var value, out _))
        {
            return "The coefficient must be a number or an expression in braces.";
        }

        // Three or more windings cannot all oppose each other fully: the energy they store would be negative.
        var least = -1.0 / (Math.Max(count, 2) - 1);
        return value.IsExpression || (value.Number >= least && value.Number <= 1) ? null
            : count <= 2 ? "The coefficient must be from -1 to 1."
            : $"The coefficient of {count} inductors must be from -1/{count - 1} to 1.";
    }

    /// <summary>Whether both couple the same two inductors.</summary>
    public bool Overlaps(InductorCoupling other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Inductors.Intersect(other.Inductors).Count() > 1;
    }

    /// <summary>The coupling between those that are left without <paramref name="removed"/>; null when that is not two.</summary>
    public InductorCoupling? Without(IReadOnlySet<ObjectId> removed)
    {
        ArgumentNullException.ThrowIfNull(removed);
        if (!Inductors.Any(removed.Contains))
        {
            return this;
        }

        var left = Inductors.RemoveAll(removed.Contains);
        return left.Length < 2 ? null : this with { Inductors = left };
    }

    public bool Equals(InductorCoupling? other) =>
        other is not null &&
        (ReferenceEquals(this, other) ||
         (Id == other.Id && Name == other.Name && Coefficient == other.Coefficient && Inductors.AsSpan().SequenceEqual(other.Inductors.AsSpan())));

    public override int GetHashCode() => HashCode.Combine(Id, Name, Coefficient);
}
