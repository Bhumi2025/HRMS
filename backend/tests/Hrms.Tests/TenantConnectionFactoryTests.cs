using Hrms.Infrastructure.Persistence.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace Hrms.Tests;

public sealed class TenantConnectionFactoryTests
{
    [Fact]
    public void Requests_reuse_connections_even_when_the_setting_turns_pooling_off()
    {
        var factory = new TenantConnectionFactory(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = "Server=x;Initial Catalog=HRMSNewDefault;Integrated Security=True",
            ["Tenancy:TenantConnectionBase"] = "Server=x;Integrated Security=True;Pooling=False",
        }).Build());

        var tenant = new SqlConnectionStringBuilder(factory.BuildTenant("HRMSAcme"));
        Assert.True(tenant.Pooling);
        Assert.Equal("HRMSAcme", tenant.InitialCatalog);
        Assert.True(new SqlConnectionStringBuilder(factory.BuildDefault()).Pooling);
    }
}
