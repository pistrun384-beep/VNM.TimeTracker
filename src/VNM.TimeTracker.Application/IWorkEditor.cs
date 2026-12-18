using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Application;

// For each directory supply either an existing ID in Work or zero and a name.
public sealed record WorkInput(Work Value, string? EmployeeName = null,
    string? TypeName = null, string? Department = null);

public interface IWorkEditor
{
    Task<IReadOnlyList<string>> DepartmentsAsync(UserRole role);
    Task<Work> CreateWorkAsync(UserRole role, WorkInput input);
    Task<Work> UpdateWorkAsync(UserRole role, Work original, WorkInput input);
}

public sealed class EmployeeChoiceRequired(IReadOnlyList<Employee> candidates)
    : InvalidOperationException("Найдено несколько исполнителей. Выберите по подразделению и ID.")
{
    public IReadOnlyList<Employee> Candidates { get; } = candidates;
}
