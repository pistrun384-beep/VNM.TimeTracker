using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;
using Xunit;

namespace VNM.TimeTracker.Tests;

public class AccessTests
{
    [Fact]
    public void MatrixMatchesRoleAgreement()
    {
        Check(UserRole.Manager, Operation.Overview, Operation.Orders, Operation.Create,
            Operation.Close, Operation.Journal);
        Check(UserRole.Engineer, Operation.Overview, Operation.Orders, Operation.Journal, Operation.Add);
        Check(UserRole.Economist, Operation.Overview, Operation.Orders, Operation.Report, Operation.Export);
        Check((UserRole)99);

        static void Check(UserRole role, params Operation[] allowed)
        {
            foreach (var action in Enum.GetValues<Operation>().Append((Operation)99))
            {
                if (allowed.Contains(action)) Access.Demand(role, action);
                else Assert.Throws<UnauthorizedAccessException>(() => Access.Demand(role, action));
            }
        }
    }
}
