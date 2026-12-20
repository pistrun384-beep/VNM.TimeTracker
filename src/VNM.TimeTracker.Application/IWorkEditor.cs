using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Application;

// For each directory supply either an existing ID in Work or zero and a name.
public sealed record WorkInput(Work Value, string? EmployeeName = null,
    string? TypeName = null, string? Department = null);

public sealed record DepartmentOption(int Id, string Name);

public interface IWorkEditor
{
    Task<IReadOnlyList<DepartmentOption>> DepartmentsAsync(UserRole role);
    Task<Work> CreateWorkAsync(UserRole role, WorkInput input);
    Task<Work> UpdateWorkAsync(UserRole role, Work original, WorkInput input);
}

public sealed class EmployeeChoiceRequired(IReadOnlyList<Employee> candidates)
    : InvalidOperationException("Найдено несколько исполнителей. Выберите по подразделению и ID.")
{
    public IReadOnlyList<Employee> Candidates { get; } = candidates;
}

public sealed class WorkTypeChoiceRequired(IReadOnlyList<WorkType> candidates)
    : InvalidOperationException("Найдено несколько типов работы. Выберите по ID.")
{
    public IReadOnlyList<WorkType> Candidates { get; } = candidates;
}

public sealed class WorkVersionConflict() : InvalidOperationException("Работа изменилась или удалена. Обновите журнал.") { }
public sealed class DuplicateWork() : InvalidOperationException("Такая работа уже есть в заказе.") { }
public sealed class ActiveWorksPreventClosure() : InvalidOperationException("Сначала завершите или отмените все работы заказа.") { }
