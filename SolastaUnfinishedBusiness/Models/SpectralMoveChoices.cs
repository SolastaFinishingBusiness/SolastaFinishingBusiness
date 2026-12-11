namespace SolastaUnfinishedBusiness.Models;

// An action and its generated walk children keep their move's original rule. Values contain no
// reference to the action, so an interrupted order cannot keep its unstarted children alive.
internal sealed class SpectralMoveChoices<T> where T : class
{
    private sealed class Choice(bool enabled)
    {
        internal readonly bool Enabled = enabled;
    }

    private readonly WeakKeyTable<T, Choice> _choices = new();

    internal void Begin(T action, bool enabled)
    {
        if (!_choices.TryGetValue(action, out _))
        {
            _choices.Add(action, new Choice(enabled));
        }
    }

    internal void Inherit(T parent, T child)
    {
        if (_choices.TryGetValue(parent, out var choice))
        {
            _choices.Add(child, choice);
        }
    }

    internal bool TryRead(T action, out bool enabled)
    {
        var found = _choices.TryGetValue(action, out var choice);
        enabled = found && choice.Enabled;
        return found;
    }

    internal bool End(T action) => _choices.Remove(action);

    internal void Clear() => _choices.Clear();
}
