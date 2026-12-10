using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class OrganizationBootstrapValidationTests
{
    [Fact]
    public void ExplicitHierarchyPreservesCommissionedIdentities()
    {
        var input = ValidHierarchy();
        OrganizationBootstrapValidation.Validate(input);
        Assert.Equal(input.ProductionLines[0].Id, input.Machines[0].ParentId);
        Assert.False(input.Machines[0].IsActive);
    }

    [Fact]
    public void MissingOrIncorrectParentsAreRejected()
    {
        var input = ValidHierarchy();
        Assert.Throws<ArgumentException>(() => OrganizationBootstrapValidation.Validate(input with
        {
            Machines = [input.Machines[0] with { ParentId = input.Sites[0].Id }]
        }));
        Assert.Throws<ArgumentException>(() => OrganizationBootstrapValidation.Validate(input with
        {
            Companies = [input.Companies[0] with { ParentId = Guid.NewGuid() }]
        }));
        Assert.Throws<ArgumentException>(() => OrganizationBootstrapValidation.Validate(input with
        {
            ProductionLines = []
        }));
    }

    [Fact]
    public void DuplicateIdentitiesAndScopedCodesAreRejected()
    {
        var input = ValidHierarchy();
        var machine = input.Machines[0];
        Assert.Throws<ArgumentException>(() => OrganizationBootstrapValidation.Validate(input with
        {
            Machines = [machine, machine with { Code = "OTHER" }]
        }));
        Assert.Throws<ArgumentException>(() => OrganizationBootstrapValidation.Validate(input with
        {
            Machines = [machine, machine with { Id = Guid.NewGuid(), Code = machine.Code.ToLowerInvariant() }]
        }));
    }

    [Fact]
    public void SameCodeInIndependentParentScopesIsAllowed()
    {
        var input = ValidHierarchy();
        var line = input.ProductionLines[0] with { Id = Guid.NewGuid(), Code = "L2" };
        var machine = input.Machines[0] with { Id = Guid.NewGuid(), ParentId = line.Id };
        OrganizationBootstrapValidation.Validate(input with
        {
            ProductionLines = [input.ProductionLines[0], line],
            Machines = [input.Machines[0], machine]
        });
    }

    [Fact]
    public void InvalidIdentityAndNamesAreRejected()
    {
        var input = ValidHierarchy();
        var machine = input.Machines[0];
        foreach (var invalid in new[] {
            machine with { Id = Guid.Empty },
            machine with { Code = " " },
            machine with { Code = new string('X', 65) },
            machine with { DisplayName = new string('X', 201) },
            machine with { DisplayName = " Machine " } })
        {
            Assert.Throws<ArgumentException>(() => OrganizationBootstrapValidation.Validate(input with
            {
                Machines = [invalid]
            }));
        }
    }

    private static OrganizationBootstrapInput ValidHierarchy()
    {
        var company = new OrganizationBootstrapNode(Guid.NewGuid(), null, "C1", "Company", true);
        var site = new OrganizationBootstrapNode(Guid.NewGuid(), company.Id, "S1", "Site", true);
        var department = new OrganizationBootstrapNode(Guid.NewGuid(), site.Id, "D1", "Department", true);
        var line = new OrganizationBootstrapNode(Guid.NewGuid(), department.Id, "L1", "Line", true);
        var machine = new OrganizationBootstrapNode(Guid.NewGuid(), line.Id, "M1", "Machine", false);
        return new([company], [site], [department], [line], [machine]);
    }
}
