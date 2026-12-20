namespace VNM.TimeTracker.Domain;

public enum WorkState { InProgress, Paused, Completed, Cancelled }
public enum UserRole { Manager, Engineer, Economist }
public record Department(string Name, string Code)
{
    public int Id { get; init; }
}
public record Employee(int Id, string FullName, string Position, string DepartmentName, UserRole Role, bool IsActive);
public record Order(string Number, string Designation, string Name, bool IsCompleted);
public record WorkType(int Id, string Name);
public record Work(int Id, string Name, int WorkTypeId, decimal Hours, string OrderNumber,
    int EmployeeId, WorkState State, DateOnly Started, DateOnly? Finished);
