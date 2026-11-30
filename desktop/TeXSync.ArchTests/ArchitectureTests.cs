using NetArchTest.Rules;
using Mono.Cecil;
using TeXSync.App;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class ArchitectureTests
{
    [Fact]
    public void WinUiAsyncWorkReturnsAnObservableTask()
    {
        using var app = ModuleDefinition.ReadModule(typeof(MainWindow).Assembly.Location);
        var asyncVoidMethods = app.GetTypes().SelectMany(type => type.Methods)
            .Where(method => method.ReturnType.MetadataType == MetadataType.Void &&
                method.CustomAttributes.Any(attribute =>
                    attribute.AttributeType.FullName == typeof(System.Runtime.CompilerServices.AsyncStateMachineAttribute).FullName))
            .Select(method => method.FullName);

        Assert.Empty(asyncVoidMethods);
    }

    [Fact]
    public void AppDoesNotUsePersistenceNetworkingOrTheWireProtocol()
    {
        var result = Types.InAssembly(typeof(MainWindow).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "System.IO", "Microsoft.Data.Sqlite", "SQLite",
                "System.Net", "Windows.Networking", "DocumentFormat.OpenXml",
                "FlatSharp", "TeXSync.Protocol", "TeXSync.Interop.NativeMethods")
            .GetResult();

        Assert.True(result.IsSuccessful, string.Join(", ", result.FailingTypeNames ?? []));

        // Figure thumbnails decode in memory. File access stays in Rust.
        using var app = ModuleDefinition.ReadModule(typeof(MainWindow).Assembly.Location);
        var storageTypes = app.GetTypeReferences().Where(type => type.Namespace.StartsWith("Windows.Storage",
            StringComparison.Ordinal) && type.FullName is not (
                "Windows.Storage.Streams.InMemoryRandomAccessStream" or
                "Windows.Storage.Streams.DataWriter" or
                "Windows.Storage.Streams.IRandomAccessStream" or
                "Windows.Storage.Streams.IOutputStream" or
                "Windows.Storage.Streams.DataWriterStoreOperation" or
                "Windows.Storage.Streams.DataReader" or
                "Windows.Storage.Streams.IBuffer" or
                "Windows.Storage.Streams.IInputStream" or
                "Windows.Storage.Streams.IRandomAccessStreamReference" or
                "Windows.Storage.Streams.IRandomAccessStreamWithContentType" or
                "Windows.Storage.Streams.RandomAccessStreamReference" or
                "Windows.Storage.Streams.DataReaderLoadOperation"));
        Assert.Empty(storageTypes);
    }
}
