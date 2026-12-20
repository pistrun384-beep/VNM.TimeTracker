using VNM.TimeTracker.Application;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Desktop;

public partial class MainViewModel
{
    private sealed record WorkDraft(string Name, string Hours, int State, DateTime? Start,
        DateTime? End, int? EmployeeId, int? TypeId, DateTime DefaultDay,
        string EmployeeText, string TypeText, string? Department, Work? Original, WorkDraft? Creation,
        IReadOnlyList<Employee>? People, IReadOnlyList<WorkType>? Kinds);

    // Test the live fields before allocating a draft. Only non-empty drafts enter the dictionary.
    private bool HasWorkInput => Editing || TaskName.Length > 0 || Hours.Length > 0 ||
        StateIndex != (int)WorkState.Completed || Started != editorDay || Finished != editorDay ||
        !string.IsNullOrWhiteSpace(Department) || EmployeeText.Length > 0 || TypeText.Length > 0;

    private readonly Dictionary<string, WorkDraft> drafts = new();
    private string? retryNumber;
    private DateTime editorDay = DateTime.Today;
    private WorkDraft? creation;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Editing), nameof(SaveLabel))]
    private Work? originalWork;
    public bool Editing => OriginalWork != null;
    public string SaveLabel => Editing ? "Сохранить" : "Добавить работу";

    [ObservableProperty] private DepartmentOption[] departmentOptions = [];
    [ObservableProperty] private string[] departments = [];
    private Dictionary<string, int> departmentIds = new(StringComparer.Ordinal);
    public int? DepartmentId => departmentIds.TryGetValue(DepartmentText, out var id) ? id : null;

    partial void OnDepartmentOptionsChanged(DepartmentOption[] value)
    {
        departmentIds = value.ToDictionary(d => d.Name, d => d.Id, StringComparer.Ordinal);
        Departments = value.Select(d => d.Name).ToArray();
        OnPropertyChanged(nameof(DepartmentId));
    }

    [ObservableProperty] private string? department;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(EmployeeOptions))]
    private IReadOnlyList<Employee>? people;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TypeOptions))]
    private IReadOnlyList<WorkType>? kinds;
    public IReadOnlyList<Employee> EmployeeOptions => People ?? Engineers;
    public IReadOnlyList<WorkType> TypeOptions => Kinds ?? Types;
    private ILookup<string, Employee> engineersByName =
        Array.Empty<Employee>().ToLookup(e => e.FullName, StringComparer.OrdinalIgnoreCase);

    // Keep typed names eligible for server-side disambiguation, including equivalent Unicode spellings.
    private static string NameKey(string text) =>
        string.Join(" ", text.Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private bool NeedsDepartment => Engineer && Executor == null && string.IsNullOrWhiteSpace(Department) && People == null &&
        !string.IsNullOrWhiteSpace(EmployeeText) && !engineersByName.Contains(NameKey(EmployeeText));

    // A department kept while correcting a typo must not silently narrow a known name.
    private enum NameMatch { None, ChooseId, ConfirmNew }
    private NameMatch match;
    [ObservableProperty] private bool confirmNewEmployee;
    public bool ShowEmployeeConfirmation => match == NameMatch.ConfirmNew;
    private bool NeedsEmployeeChoice => match == NameMatch.ChooseId ||
        (ShowEmployeeConfirmation && !ConfirmNewEmployee);

    private void CheckEmployeeName()
    {
        ConfirmNewEmployee = false;
        match = NameMatch.None;
        if (Engineer && Executor == null && EnteredDepartment is { } unit && !string.IsNullOrWhiteSpace(EmployeeText))
        {
            var matches = engineersByName[NameKey(EmployeeText)];
            if (matches.Any(e => !SameUnit(e.DepartmentName, unit)))
                match = matches.Any(e => SameUnit(e.DepartmentName, unit)) ? NameMatch.ChooseId : NameMatch.ConfirmNew;
        }
        OnPropertyChanged(nameof(ShowEmployeeConfirmation));
        UpdateAssignment();
    }

    partial void OnConfirmNewEmployeeChanged(bool value) => UpdateAssignment();

    partial void OnEngineersChanged(Employee[] value)
    {
        engineersByName = value.ToLookup(e => NameKey(e.FullName), StringComparer.OrdinalIgnoreCase);
        OnPropertyChanged(nameof(EmployeeOptions));
        CheckEmployeeName();
    }
    partial void OnTypesChanged(WorkType[] value) => OnPropertyChanged(nameof(TypeOptions));

    // Text edits invalidate the ID even if the user later retypes the same name.
    private string employeeText = "", typeText = "";
    public string EmployeeText
    {
        get => employeeText;
        set
        {
            if (!SetProperty(ref employeeText, value)) return;
            SetProperty(ref executor, null, nameof(Executor));
            if (string.IsNullOrWhiteSpace(value)) Department = null;
            People = null;
            CheckEmployeeName();
        }
    }

    public string TypeText
    {
        get => typeText;
        set
        {
            if (!SetProperty(ref typeText, value)) return;
            SetProperty(ref selectedType, null, nameof(SelectedType));
            Kinds = null;
            UpdateAssignment();
        }
    }

    private Employee? executor;
    public Employee? Executor
    {
        get => executor;
        set
        {
            SetProperty(ref executor, value);
            SetProperty(ref employeeText, value?.FullName ?? "", nameof(EmployeeText));
            Department = null;
            People = null;
            CheckEmployeeName();
        }
    }

    private WorkType? selectedType;
    public WorkType? SelectedType
    {
        get => selectedType;
        set
        {
            SetProperty(ref selectedType, value);
            SetProperty(ref typeText, value?.Name ?? "", nameof(TypeText));
            Kinds = null;
            UpdateAssignment();
        }
    }

    // WPF clears SelectedItem as ItemsSource changes. Ignore those transient nulls.
    public Employee? EmployeePick { get => Executor; set { if (value != null) Executor = value; } }
    public WorkType? TypePick { get => SelectedType; set { if (value != null) SelectedType = value; } }
    public bool CanEnterDepartment => Executor == null;
    private bool SameUnit(string left, string right) =>
        departmentIds.ContainsKey(right) ? left == right :
        string.Equals(NameKey(left), NameKey(right), StringComparison.OrdinalIgnoreCase);
    private string? EnteredDepartment => string.IsNullOrWhiteSpace(Department) ? null : Department;
    public string DepartmentText
    {
        get
        {
            if (Executor != null) return Executor.DepartmentName;
            if (Department != null) return Department;
            var matches = engineersByName[NameKey(EmployeeText)].Take(2).ToArray();
            return matches.Length == 1 ? matches[0].DepartmentName : "";
        }
        set
        {
            if (CanEnterDepartment) Department = value;
        }
    }

    partial void OnDepartmentChanged(string? value)
    {
        People = null;
        CheckEmployeeName();
    }

    private WorkDraft CurrentDraft() => new(TaskName, Hours, StateIndex, Started, Finished,
        Executor?.Id, SelectedType?.Id, editorDay, EmployeeText, TypeText, Department,
        OriginalWork, creation, People, Kinds);

    public bool HasUnsavedInput => (!Manager && ((savedManualNumber && orderDraft.Number.Length > 0) ||
        orderDraft.Designation.Length > 0 || orderDraft.Title.Length > 0)) || (manualNumber && Number.Length > 0) || Designation.Length > 0 || Title.Length > 0 ||
        (Engineer && Ready && Selected != null && HasWorkInput) || drafts.Count != 0;

    private void RememberDraft(Order? order)
    {
        if (!Engineer || order == null) return;
        if (HasWorkInput) drafts[order.Number] = CurrentDraft();
        else drafts.Remove(order.Number);
    }

    private void Restore(WorkDraft draft)
    {
        editorDay = draft.DefaultDay;
        TaskName = draft.Name;
        Hours = draft.Hours;
        StateIndex = draft.State;
        Started = draft.Start;
        Finished = draft.End;
        OriginalWork = draft.Original;
        creation = draft.Creation;
        // Never reinterpret a missing directory ID as a request to create a person.
        Executor = Engineers.FirstOrDefault(e => e.Id == draft.EmployeeId);
        SelectedType = Types.FirstOrDefault(t => t.Id == draft.TypeId);
        if (draft.EmployeeId == null) EmployeeText = draft.EmployeeText;
        if (draft.TypeId == null) TypeText = draft.TypeText;
        Department = draft.Department;
        People = draft.People;
        Kinds = draft.Kinds;
        UpdateAssignment();
    }

    private void OpenEditor(Order? order)
    {
        if (!Engineer) order = null;
        if (order != null && drafts.Remove(order.Number, out var draft))
        {
            Restore(draft);
            return;
        }

        if (HasWorkInput || editorDay != DateTime.Today) ResetWork();
    }

    [RelayCommand]
    private void EditWork(int id)
    {
        if (!AllowCommand(Operation.Add) || !Editable || Busy || Editing) return;
        var work = journal.SingleOrDefault(r => r.Work.Id == id)?.Work;
        if (work == null || work.OrderNumber != Selected?.Number ||
            work.State is not (WorkState.InProgress or WorkState.Paused)) return;
        creation = HasWorkInput ? CurrentDraft() : null;
        OriginalWork = work;
        TaskName = work.Name;
        Hours = work.Hours == 0 ? "" : work.Hours.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));
        StateIndex = (int)work.State;
        Started = work.Started.ToDateTime(TimeOnly.MinValue);
        Finished = work.Finished?.ToDateTime(TimeOnly.MinValue) ?? DateTime.Today;
        Executor = Engineers.FirstOrDefault(e => e.Id == work.EmployeeId);
        SelectedType = Types.FirstOrDefault(t => t.Id == work.WorkTypeId);
        Message = "";
        UpdateJournal();
    }

    [RelayCommand]
    private void CancelEdit()
    {
        if (Busy || !Engineer || !Editing) return;
        if (creation != null) Restore(creation);
        else ResetWork();
        Message = "";
        UpdateJournal();
    }
}
