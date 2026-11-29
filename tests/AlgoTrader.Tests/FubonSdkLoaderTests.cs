using AlgoTrader.Infrastructure.FubonNeo;

namespace AlgoTrader.Tests;

public class FubonSdkLoaderTests
{
    [Fact]
    public void Sdk_type_is_absent_without_a_local_assembly()
    {
        var type = FubonSdkLoader.ResolveSdkType("/nonexistent/FubonNeo.dll");
        Assert.Null(type);
    }

    [Fact]
    public void Gateway_reports_not_linked_without_sdk()
    {
        var gateway = new FubonSdkGateway();
        Assert.False(gateway.IsLinked);
        Assert.Contains("not found", gateway.LinkDetail ?? "", StringComparison.OrdinalIgnoreCase);
    }
}