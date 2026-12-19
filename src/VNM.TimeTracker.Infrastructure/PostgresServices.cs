using VNM.TimeTracker.Application;

namespace VNM.TimeTracker.Infrastructure;

public sealed partial class PostgresServices : IOrderService, IWorkService, IWorkEditor, IEmployeeService, IWorkTypeService, IReportService, IRoleQueries
{
    private static ProductionContext Open() => ProductionContext.FromEnvironment();
}
