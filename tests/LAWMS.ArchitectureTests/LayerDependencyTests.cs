using AwesomeAssertions;
using NetArchTest.Rules;

namespace LAWMS.ArchitectureTests;

public class LayerDependencyTests
{
    private static readonly System.Reflection.Assembly SharedKernel = typeof(SharedKernel.Result).Assembly;
    private static readonly System.Reflection.Assembly Domain = typeof(Domain.AssemblyReference).Assembly;
    private static readonly System.Reflection.Assembly Application = typeof(Application.DependencyInjection).Assembly;
    private static readonly System.Reflection.Assembly Infrastructure = typeof(Infrastructure.DependencyInjection).Assembly;

    [Fact]
    public void SharedKernel_depends_on_no_project() =>
        Types.InAssembly(SharedKernel).ShouldNot()
            .HaveDependencyOnAny("Domain", "Application", "Infrastructure", "API")
            .GetResult().IsSuccessful.Should().BeTrue();

    [Fact]
    public void Domain_does_not_depend_on_outer_layers() =>
        Types.InAssembly(Domain).ShouldNot()
            .HaveDependencyOnAny("Application", "Infrastructure", "API")
            .GetResult().IsSuccessful.Should().BeTrue();

    [Fact]
    public void Application_does_not_depend_on_Infrastructure_or_API() =>
        Types.InAssembly(Application).ShouldNot()
            .HaveDependencyOnAny("Infrastructure", "API")
            .GetResult().IsSuccessful.Should().BeTrue();

    [Fact]
    public void Infrastructure_does_not_depend_on_API() =>
        Types.InAssembly(Infrastructure).ShouldNot()
            .HaveDependencyOn("API")
            .GetResult().IsSuccessful.Should().BeTrue();
}
