using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Application;

public enum Operation { Overview, Orders, Create, Close, Journal, Add, Report, Export }

// The selected role is a UI mode, not a verified identity.
public static class Access
{
    public const string Denied = "Для выбранной роли действие недоступно.";

    public static bool Allows(UserRole role, Operation action) => action switch
    {
        Operation.Overview or Operation.Orders => role is UserRole.Manager or UserRole.Engineer or UserRole.Economist,
        Operation.Create or Operation.Close => role == UserRole.Manager,
        Operation.Journal => role is UserRole.Manager or UserRole.Engineer,
        Operation.Add => role == UserRole.Engineer,
        Operation.Report or Operation.Export => role == UserRole.Economist,
        _ => false
    };

    public static void Demand(UserRole role, Operation action)
    {
        if (!Allows(role, action)) throw new UnauthorizedAccessException(Denied);
    }
}

public sealed record OverviewWork(int Id, string OrderNumber, string Name, DateOnly? Finished,
    decimal Hours, string WorkTypeName);

public interface IRoleQueries
{
    Task<IReadOnlyList<OverviewWork>> OverviewAsync(UserRole role);
    Task<IReadOnlyList<ReportRow>> JournalAsync(UserRole role, string number);
}
