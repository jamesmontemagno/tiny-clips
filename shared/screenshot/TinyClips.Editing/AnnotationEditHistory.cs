namespace TinyClips.Core.Editing;

/// <summary>
/// Bounded, snapshot-based annotation history. A group coalesces a pointer or slider gesture
/// into one step; a new edit after undo discards the redo branch.
/// </summary>
public sealed class AnnotationEditHistory<T>(T initialState, IEqualityComparer<T> comparer, int capacity = 100)
{
    private readonly List<T> _states = [initialState];
    private int _index;
    private int? _groupStart;

    public bool CanUndo => _index > 0;
    public bool CanRedo => _index + 1 < _states.Count;
    public bool IsGrouping => _groupStart.HasValue;
    public T Current => _states[_index];
    public T Previous => _states[_index - 1];
    public T Next => _states[_index + 1];
    public IEnumerable<T> States => _states;

    public void BeginGroup() => _groupStart ??= _index;

    public void EndGroup() => _groupStart = null;

    public void Record(T state)
    {
        if (comparer.Equals(Current, state))
            return;

        if (_groupStart is { } start && _index > start)
        {
            if (comparer.Equals(_states[start], state))
            {
                _states.RemoveRange(start + 1, _states.Count - start - 1);
                _index = start;
            }
            else
            {
                _states[_index] = state;
            }
            return;
        }

        DiscardRedo();
        _states.Add(state);
        _index++;
        if (_states.Count > Math.Max(2, capacity + 1))
        {
            _states.RemoveAt(0);
            _index--;
            if (_groupStart is { } group) _groupStart = Math.Max(0, group - 1);
        }
    }

    internal void TrimToLast(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        var remove = Math.Min(_index, _states.Count - count);
        if (remove <= 0) return;
        EndGroup();
        _states.RemoveRange(0, remove);
        _index -= remove;
    }

    public void DiscardRedo()
    {
        if (CanRedo) _states.RemoveRange(_index + 1, _states.Count - _index - 1);
    }

    public T Undo()
    {
        EndGroup();
        if (!CanUndo) throw new InvalidOperationException("No annotation edit to undo.");
        return _states[--_index];
    }

    public T Redo()
    {
        EndGroup();
        if (!CanRedo) throw new InvalidOperationException("No annotation edit to redo.");
        return _states[++_index];
    }

    public AnnotationEditHistory<T> Copy()
    {
        var copy = new AnnotationEditHistory<T>(_states[0], comparer, capacity);
        copy._states.Clear();
        copy._states.AddRange(_states);
        copy._index = _index;
        return copy;
    }
}
