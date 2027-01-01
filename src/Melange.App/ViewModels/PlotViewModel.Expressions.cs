using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Results;
using Melange.Results.Digital;
using Melange.Results.Expressions;

namespace Melange.App.ViewModels;

/// <summary>A named expression got another name.</summary>
public sealed class ExpressionRenamedEventArgs(string name, string newName) : EventArgs
{
    public string Name { get; } = name;

    public string NewName { get; } = newName;
}

/// <summary>
/// The expressions of a plot. One can have a name (<c>gain = V(out)/V(in)</c>), which the plot shows and other expressions
/// can use; when it changes, those that use it change with it.
/// </summary>
public sealed partial class PlotViewModel
{
    private readonly List<VectorItemViewModel> _expressions = [];

    /// <summary>The expressions, as written with their names, in the order they were added.</summary>
    public IReadOnlyList<string> Expressions => [.. _expressions.Select(e => e.Source)];

    /// <summary>Raised when the user gives a named expression another name, before <see cref="Expressions"/> changes.</summary>
    public event EventHandler<ExpressionRenamedEventArgs>? ExpressionRenamed;

    /// <summary>What is typed in the expression box.</summary>
    [ObservableProperty]
    public partial string ExpressionText { get; set; } = "";

    /// <summary>What could be typed in the expression box at the caret: named expressions, the results' vectors and the functions.</summary>
    public Completion Complete(string text, int caret, bool all) =>
        Completion.Of(text, caret, [.. _expressions.Where(e => e.IsNamed).Select(e => e.Name), .. Waveform._all.Select(v => v.DisplayName)], TraceExpression.Functions, all);

    /// <summary>What is wrong with <see cref="ExpressionText"/>, after trying to add it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExpressionProblem))]
    public partial string? ExpressionProblem { get; private set; }

    public bool HasExpressionProblem => ExpressionProblem is not null;

    /// <summary>The expression being changed in the box; null when the box adds a new one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditingExpression))]
    public partial VectorItemViewModel? EditedExpression { get; private set; }

    public bool IsEditingExpression => EditedExpression is not null;

    /// <summary>Adds the expression in the box and plots it, or replaces the one being edited; keeps the text and says why when it is not valid.</summary>
    [RelayCommand]
    private void SubmitExpression()
    {
        if (string.IsNullOrWhiteSpace(ExpressionText))
        {
            CancelExpression();
            return;
        }

        var edited = EditedExpression;
        var (name, formula) = ExpressionNames.Split(ExpressionText);
        if (name is not null && (ProblemWith(name) ?? (Uses(formula, name) ? $"{name} cannot be worked out from itself." : null)) is { } why)
        {
            ExpressionProblem = why;
            return;
        }

        if (!TraceExpression.TryParse(formula, Waveform.Plot, out var expression, out var problem, FindForUser))
        {
            ExpressionProblem = problem!.Message;
            return;
        }

        // The same thing again, or a new meaning for a name there is already.
        var item = name is null
            ? FindForUserItem(expression!.Text) ?? _expressions.Find(e => string.Equals(e.Name, expression.Text, StringComparison.OrdinalIgnoreCase))
            : FindNamed(name);
        if (item is null || (item.HasProblem && !item.IsNamed))
        {
            var at = edited is not null ? _expressions.IndexOf(edited) : _expressions.Count;
            item = NewItem(name, formula);
            _expressions.Insert(Math.Max(at, 0), item);
        }

        var changed = new HashSet<VectorItemViewModel>();
        if (name is not null)
        {
            item.Expression = formula;
        }

        if (item.IsExpression)
        {
            changed.Add(item);
        }

        if (edited is not null && !ReferenceEquals(edited, item))
        {
            // Its trace keeps its colour and place in the legend.
            var place = Legend.IndexOf(edited);
            if (place >= 0 && !Legend.Contains(item))
            {
                item.Color = edited.Color;
                Legend[place] = item;
            }

            _expressions.Remove(edited);
            edited.IsPlotted = false;
            if (edited.IsNamed && item.IsNamed)
            {
                foreach (var user in _expressions.Where(e => e.IsNamed && ExpressionNames.UsedBy(e.Expression!).Contains(edited.Name)))
                {
                    user.Expression = ExpressionNames.Rename(user.Expression!, edited.Name, item.Name);
                    changed.Add(user);
                }

                ExpressionRenamed?.Invoke(this, new ExpressionRenamedEventArgs(edited.Name, item.Name));
            }

            changed.UnionWith(_expressions.Where(e => ExpressionNames.UsedBy(e.Expression!).Contains(edited.Name)));
        }

        Evaluate(changed);
        item.IsPlotted = true;
        CancelExpression();
        OnExpressionsChanged();
    }

    /// <summary>Empties the box and leaves the expression being edited as it is.</summary>
    [RelayCommand]
    private void CancelExpression()
    {
        EditedExpression = null;
        ExpressionText = "";
        ExpressionProblem = null;
    }

    [RelayCommand]
    private void EditExpression(VectorItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ExpressionText = item.Source;
        EditedExpression = item;
        ExpressionProblem = item.Problem;
    }

    /// <summary>Puts an expression in the box to give it a name, or another one; the view selects the name.</summary>
    /// <returns>How long the name in the box is.</returns>
    public int StartNaming(VectorItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        EditExpression(item);
        if (item.IsNamed)
        {
            return item.Name.Length;
        }

        var name = "name";
        for (var n = 2; FindNamed(name) is not null; n++)
        {
            name = $"name{n}";
        }

        ExpressionText = ExpressionNames.Join(name, item.Expression ?? item.Name);
        return name.Length;
    }

    [RelayCommand]
    private void RemoveExpression(VectorItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_expressions.Remove(item))
        {
            if (ReferenceEquals(EditedExpression, item))
            {
                CancelExpression();
            }

            item.IsPlotted = false;
            if (item.IsNamed)
            {
                Evaluate(_expressions.Where(e => ExpressionNames.UsedBy(e.Expression!).Contains(item.Name)));
            }

            OnExpressionsChanged();
        }
    }

    /// <summary>
    /// Adds expressions saved with a layout, not plotted yet. One these results cannot evaluate is kept, marked with
    /// the reason, so it works again once the circuit has its nets back.
    /// </summary>
    public void RestoreExpressions(IEnumerable<string> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (Add(texts))
        {
            OnExpressionsChanged();
        }
    }

    /// <summary>Makes the named expressions the given ones; those without a name stay.</summary>
    /// <param name="texts">The expressions with their names.</param>
    /// <param name="renamed">One of them that had another name; its trace stays.</param>
    public void SetNamedExpressions(IReadOnlyList<string> texts, (string From, string To)? renamed = null)
    {
        ArgumentNullException.ThrowIfNull(texts);
        var trace = renamed is var (from, _) && FindNamed(from) is { IsPlotted: true } old ? (old.Color, old.IsHidden) : default((Avalonia.Media.Color Color, bool IsHidden)?);
        if (renamed is var (name, newName))
        {
            foreach (var user in _expressions.Where(e => !e.IsNamed && ExpressionNames.UsedBy(e.Expression!).Contains(name)).ToList())
            {
                Rewrite(user, ExpressionNames.Rename(user.Expression!, name, newName));
            }
        }

        var names = texts.Select(t => ExpressionNames.Split(t).Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var gone = _expressions.Where(e => e.IsNamed && !names.Contains(e.Name)).ToList();
        foreach (var item in gone)
        {
            _expressions.Remove(item);
            item.IsPlotted = false;
        }

        Evaluate(_expressions.Where(e => ExpressionNames.UsedBy(e.Expression!).Overlaps(gone.Select(g => g.Name))));
        if (Add(texts) || gone.Count > 0)
        {
            OnExpressionsChanged();
        }

        if (trace is var (color, isHidden) && renamed is { } change && FindNamed(change.To) is { } now)
        {
            (now.IsPlotted, now.Color, now.IsHidden) = (true, color, isHidden);
        }
    }

    /// <summary>Puts another expression without a name in the place of one: it is known by its text, so it becomes another one.</summary>
    private VectorItemViewModel Rewrite(VectorItemViewModel item, string formula)
    {
        var renewed = NewItem(null, formula);
        var place = Legend.IndexOf(item);
        _expressions[_expressions.IndexOf(item)] = renewed;
        if (ReferenceEquals(EditedExpression, item))
        {
            EditedExpression = renewed;
        }

        if (place >= 0)
        {
            renewed.Color = item.Color;
            Legend[place] = renewed;
            renewed.IsPlotted = true;
            renewed.IsHidden = item.IsHidden;
        }

        return renewed;
    }

    /// <summary>
    /// Shows vectors under other names because nets or parts were renamed, and changes the expressions along with them. The traces
    /// stay as they are.
    /// </summary>
    /// <param name="displayName">As for <see cref="Rename"/>.</param>
    /// <param name="rewrite">An expression with the new names.</param>
    public void RenameInTexts(Func<string, string?> displayName, Func<string, string> rewrite)
    {
        ArgumentNullException.ThrowIfNull(rewrite);
        Rename(displayName);
        if (EditedExpression is not null)
        {
            ExpressionText = rewrite(ExpressionText);
        }

        var changed = new List<VectorItemViewModel>();
        foreach (var item in _expressions.ToList())
        {
            if (rewrite(item.Expression!) is not { } formula || formula == item.Expression)
            {
                continue;
            }

            if (item.IsNamed)
            {
                item.Expression = formula;
                changed.Add(item);
            }
            else
            {
                changed.Add(Rewrite(item, formula));
            }
        }

        Evaluate(changed);
        OnExpressionsChanged();
        if (Legend.Count > 0)
        {
            Loaded = RefreshAsync();
        }
    }

    /// <summary>Adds what is not there yet, and gives names there are their new meaning; whether that changed anything.</summary>
    private bool Add(IEnumerable<string> texts)
    {
        var changed = new List<VectorItemViewModel>();
        foreach (var text in texts.Where(t => !string.IsNullOrWhiteSpace(t)))
        {
            var (name, formula) = ExpressionNames.Split(text);
            var item = name is null ? Find(formula) : FindNamed(name);
            if (item is null)
            {
                item = NewItem(name, formula);

                // Named ones first: the others can use them.
                _expressions.Insert(name is null ? _expressions.Count : _expressions.FindLastIndex(e => e.IsNamed) + 1, item);
                changed.Add(item);
            }
            else if (name is not null && item.Expression != formula)
            {
                item.Expression = formula;
                changed.Add(item);
            }
        }

        Evaluate(changed);
        return changed.Count > 0;
    }

    private VectorItemViewModel NewItem(string? name, string formula) => new(Missing(name ?? formula), OnVectorChanged) { Expression = formula, IsNamed = name is not null };

    /// <summary>
    /// Works out expressions, and the others that use them by name. One that uses another waits for it, so the order they are
    /// listed in does not matter.
    /// </summary>
    /// <param name="items">Those that changed.</param>
    /// <param name="replaced">Told the old and the new values of each.</param>
    private void Evaluate(IEnumerable<VectorItemViewModel> items, Action<ResultVector, ResultVector>? replaced = null)
    {
        var waiting = items.ToList();
        for (var i = 0; i < waiting.Count; i++)
        {
            if (waiting[i].IsNamed)
            {
                waiting.AddRange(_expressions.Where(e => !waiting.Contains(e) && ExpressionNames.UsedBy(e.Expression!).Contains(waiting[i].Name)));
            }
        }

        if (waiting.Count == 0)
        {
            return;
        }

        var plotted = waiting.Any(Legend.Contains);
        while (waiting.Count > 0)
        {
            var ready = waiting.Find(w => !waiting.Any(o => o.IsNamed && ExpressionNames.UsedBy(w.Expression!).Contains(o.Name)));
            var item = ready ?? waiting[0];
            waiting.Remove(item);
            var before = item.Vector;
            if (ready is null)
            {
                item.SetValues(Missing(item.Name), null, [], $"{item.Name} cannot be worked out from itself.");
            }
            else if (TraceExpression.TryParse(item.Expression, Waveform.Plot, out var expression, out var problem, FindForUser, item.Name))
            {
                item.SetValues(
                    Spectrum?.Transform(expression!.Vector) ?? expression!.Vector,
                    expression!.Vector,
                    [.. expression.References.SelectMany(r => FindNamed(r.Name)?.References ?? [r.Name]).Distinct()],
                    null);
            }
            else
            {
                item.SetValues(Missing(item.Name), null, [], problem!.Message);
            }

            replaced?.Invoke(before, item.Vector);
        }

        if (plotted && replaced is null)
        {
            Loaded = RefreshAsync();
        }
    }

    /// <summary>Why a name cannot be given to an expression here; null when it can.</summary>
    private string? ProblemWith(string name) =>
        ExpressionNames.ProblemWith(name) ?? (FindForUserItem(name) is not null ? $"{name} is a vector of these results. Choose another name." : null);

    /// <summary>Whether a formula uses a named expression, by itself or through others.</summary>
    private bool Uses(string formula, string name)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var open = new Stack<string>([formula]);
        while (open.TryPop(out var text))
        {
            foreach (var used in ExpressionNames.UsedBy(text).Where(seen.Add))
            {
                if (FindNamed(used)?.Expression is { } next)
                {
                    open.Push(next);
                }
            }
        }

        return seen.Contains(name);
    }

    private VectorItemViewModel? FindNamed(string name) => _expressions.Find(e => e.IsNamed && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A vector by the name the user sees, else by the simulator's.</summary>
    private VectorItemViewModel? FindForUserItem(string name) =>
        _all.Find(v => string.Equals(v.DisplayName, name, StringComparison.OrdinalIgnoreCase)) ??
        _all.Find(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>What a name in an expression stands for: a vector of the waveform, its x axis, or a named expression.</summary>
    private ResultVector? FindForUser(string name) =>
        Waveform.FindForUserItem(name)?.Vector
        ?? (string.Equals(Waveform.Plot.Scale?.Name, name, StringComparison.OrdinalIgnoreCase) ? Waveform.Plot.Scale : null)
        ?? FindNamed(name)?.Evaluated
        ?? VoltageOfDigital(name);

    /// <summary>The voltage a digital signal stands for, when an expression asks for <c>V(clk)</c>.</summary>
    private ResultVector? VoltageOfDigital(string name) => name.StartsWith("V(", StringComparison.OrdinalIgnoreCase) && OtherKind(name) is { } digital &&
        Waveform.FindForUserItem(digital)?.Vector.Storage is DigitalStorage storage ? Waveform.Plot.Find($"V({storage.Signal.Net})") : null;

    private ResultVector Missing(string name) => new(name, VectorKind.Other, new MissingValues(Plot.PointCount));

    private void OnExpressionsChanged()
    {
        OnFilterChanged(Filter);
        OnPropertyChanged(nameof(Expressions));
    }

    /// <summary>Stands in for the values of an expression these results cannot evaluate: all gaps.</summary>
    private sealed class MissingValues(int length) : IVectorStorage
    {
        public int Length => length;

        public bool IsComplex => false;

        public double GetReal(int index) => double.NaN;

        public System.Numerics.Complex GetComplex(int index) => new(double.NaN, 0);
    }
}
