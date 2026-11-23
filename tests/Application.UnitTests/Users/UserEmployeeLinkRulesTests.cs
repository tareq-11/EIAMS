using System.Linq;
using Domain.Users;

namespace Application.UnitTests.Users;

public sealed class UserEmployeeLinkRulesTests
{
    private static User CreateUser() =>
        User.Create(Guid.NewGuid(), "user@example.com", "First", "Last", "hash");

    [Fact]
    public void LinkToEmployee_Should_RejectASecondLink()
    {
        User user = CreateUser();
        var firstEmployeeId = Guid.NewGuid();
        var secondEmployeeId = Guid.NewGuid();

        user.LinkToEmployee(firstEmployeeId);

        InvalidOperationException exception = Should.Throw<InvalidOperationException>(
            () => user.LinkToEmployee(secondEmployeeId));
        exception.Message.ShouldBe(UserErrors.AlreadyLinkedToEmployee.Description);
        user.EmployeeId.ShouldBe(firstEmployeeId);
    }

    [Fact]
    public void LinkToEmployee_Should_RejectReLinkingTheSameEmployee()
    {
        User user = CreateUser();
        var employeeId = Guid.NewGuid();
        user.LinkToEmployee(employeeId);
        user.ClearDomainEvents();

        Should.Throw<InvalidOperationException>(() => user.LinkToEmployee(employeeId));

        user.EmployeeId.ShouldBe(employeeId);
        user.DomainEvents.Any(e => e is UserLinkedToEmployeeDomainEvent).ShouldBeFalse();
    }

    [Fact]
    public void UnlinkFromEmployee_Should_ClearTheLinkAndRaiseTheDomainEvent()
    {
        User user = CreateUser();
        var employeeId = Guid.NewGuid();
        user.LinkToEmployee(employeeId);
        user.ClearDomainEvents();
        int originalRowVersion = user.RowVersion;

        user.UnlinkFromEmployee(employeeId);

        user.EmployeeId.ShouldBeNull();
        user.RowVersion.ShouldBe(originalRowVersion + 1);
        user.DomainEvents.OfType<UserUnlinkedFromEmployeeDomainEvent>().Count().ShouldBe(1);
        UserUnlinkedFromEmployeeDomainEvent raised =
            user.DomainEvents.OfType<UserUnlinkedFromEmployeeDomainEvent>().Single();
        raised.UserId.ShouldBe(user.Id);
        raised.EmployeeId.ShouldBe(employeeId);
    }

    [Fact]
    public void UnlinkFromEmployee_Should_RejectAnEmployeeThatIsNotLinked()
    {
        User user = CreateUser();
        var linkedEmployeeId = Guid.NewGuid();
        user.LinkToEmployee(linkedEmployeeId);

        InvalidOperationException exception = Should.Throw<InvalidOperationException>(
            () => user.UnlinkFromEmployee(Guid.NewGuid()));
        exception.Message.ShouldBe(UserErrors.NotLinkedToEmployee.Description);
        user.EmployeeId.ShouldBe(linkedEmployeeId);
    }
}
