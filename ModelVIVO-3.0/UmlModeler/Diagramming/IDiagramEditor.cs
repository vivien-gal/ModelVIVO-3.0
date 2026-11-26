namespace UmlModeler.Diagramming;

/// <summary>
/// A diagramszerkesztők (osztálydiagram, állapotgép) közös felülete. A főablak ezen keresztül
/// kezeli az éppen aktív fül szerkesztőjét (törlés, kijelölés, export).
/// </summary>
public interface IDiagramEditor
{
    /// <summary>A kijelölt modellelem vagy null.</summary>
    object? Selected { get; }

    /// <summary>Éppen új elem létrehozása folyik-e.</summary>
    bool IsCreating { get; }

    event EventHandler? SelectionChanged;

    void Select(object? item);
    void DeleteSelected();
    void CancelMode();
    void Redraw();
    void ExportPng(string path);
}
