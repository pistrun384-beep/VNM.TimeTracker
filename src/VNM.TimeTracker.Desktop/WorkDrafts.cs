using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Desktop;

public partial class MainViewModel
{
    // Only inactive editors are cached. Never carry work fields across order numbers.
    private sealed record WorkDraft(string Name, string Hours, int State, DateTime? Start,
        DateTime? End, int? EmployeeId, int? TypeId, DateTime DefaultDay, (int? Employee, int? Type) InitialAssignment)
    {
        public bool HasInput => Name.Length > 0 || Hours.Length > 0 ||
            State != (int)WorkState.Completed || Start != DefaultDay || End != DefaultDay ||
            (EmployeeId, TypeId) != InitialAssignment;
    }

    private readonly Dictionary<string, WorkDraft> drafts = new();
    private string? retryNumber;
    private DateTime editorDay = DateTime.Today;

    // Automatic selections and values retained after a save are the clean baseline.
    private (int? Employee, int? Type) initialAssignment;

    private WorkDraft CurrentDraft() => new(TaskName, Hours, StateIndex, Started, Finished,
        Executor?.Id, SelectedType?.Id, editorDay, initialAssignment);

    public bool HasUnsavedInput => (!Manager && (orderDraft.Number.Length > 0 ||
        orderDraft.Designation.Length > 0 || orderDraft.Title.Length > 0)) || Number.Length > 0 || Designation.Length > 0 || Title.Length > 0 ||
        (Engineer && Ready && Selected != null && CurrentDraft().HasInput) || drafts.Values.Any(d => d.HasInput);

    private void RememberDraft(Order? order)
    {
        if (Engineer && order != null) drafts[order.Number] = CurrentDraft();
    }

    private void OpenEditor(Order? order)
    {
        if (!Engineer) order = null;
        if (order != null && drafts.Remove(order.Number, out var draft))
        {
            editorDay = draft.DefaultDay;
            // A removed directory item is no longer a selectable default.
            initialAssignment = (
                Engineers.FirstOrDefault(e => e.Id == draft.InitialAssignment.Employee)?.Id,
                Types.FirstOrDefault(t => t.Id == draft.InitialAssignment.Type)?.Id);
            TaskName = draft.Name;
            Hours = draft.Hours;
            StateIndex = draft.State;
            Started = draft.Start;
            Finished = draft.End;
            // Do not silently substitute a different person or type after a refresh.
            Executor = Engineers.FirstOrDefault(e => e.Id == draft.EmployeeId);
            SelectedType = Types.FirstOrDefault(t => t.Id == draft.TypeId);
            return;
        }

        ResetWork();
        Executor = order != null && Engineers.Length == 1 ? Engineers[0] : null;
        SelectedType = order != null && Types.Length == 1 ? Types[0] : null;
        initialAssignment = (Executor?.Id, SelectedType?.Id);
    }
}
