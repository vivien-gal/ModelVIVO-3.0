namespace UmlModeler.Services;

/// <summary>
/// Pillanatkép-alapú visszavonás/újra. Minden állapot a modell teljes JSON-képe.
/// Egyszerű és megbízható: bármilyen változás (húzás, átnevezés, törlés) visszavonható.
/// </summary>
public class UndoManager
{
    private const int MaxStates = 100;
    private readonly List<string> _states = new();
    private int _index = -1;

    public bool CanUndo => _index > 0;
    public bool CanRedo => _index >= 0 && _index < _states.Count - 1;

    public void Reset(string state)
    {
        _states.Clear();
        _states.Add(state);
        _index = 0;
    }

    /// <summary>Új állapot rögzítése (ha különbözik az aktuálistól).</summary>
    public void Record(string state)
    {
        if (_index >= 0 && _states[_index] == state) return;
        if (_index < _states.Count - 1)
            _states.RemoveRange(_index + 1, _states.Count - _index - 1);
        _states.Add(state);
        if (_states.Count > MaxStates) _states.RemoveAt(0);
        _index = _states.Count - 1;
    }

    public string Undo() => _states[--_index];

    public string Redo() => _states[++_index];
}
