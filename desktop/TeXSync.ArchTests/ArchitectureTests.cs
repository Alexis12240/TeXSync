using NetArchTest.Rules;
using TeXSync.App;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class ArchitectureTests
{
    [Fact]
    public void AppDoesNotUsePersistenceNetworkingOrTheWireProtocol()
    {
        var result = Types.InAssembly(typeof(MainWindow).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "System.IO", "Windows.Storage", "Microsoft.Data.Sqlite", "SQLite",
                "System.Net", "Windows.Networking", "DocumentFormat.OpenXml",
                "FlatSharp", "TeXSync.Protocol", "TeXSync.Interop.NativeMethods")
            .GetResult();

        Assert.True(result.IsSuccessful, string.Join(", ", result.FailingTypeNames ?? []));
    }
}
