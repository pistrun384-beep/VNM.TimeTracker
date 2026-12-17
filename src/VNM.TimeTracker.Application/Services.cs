using VNM.TimeTracker.Domain;
namespace VNM.TimeTracker.Application;

public interface IEmployeeService
{
    Task<IReadOnlyList<Employee>> ListAsync();
}
public interface IWorkTypeService
{
    Task<IReadOnlyList<WorkType>> ListAsync();
}
public interface IReportService
{
    Task<OverviewData> OverviewAsync(UserRole role);
    Task<IReadOnlyList<OrderReport>> BuildAsync(UserRole role, IReadOnlyCollection<string> orderNumbers);
}
public record OrderReport(Order Order, IReadOnlyList<ReportRow> Rows, decimal TotalHours);
public record ReportRow(Work Work, string EmployeeName, string DepartmentName, string WorkTypeName);
