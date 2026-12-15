using Microsoft.Data.SqlClient;
using Shouldly;

namespace EnergyTracker.Infrastructure.Tests;

// SqlClient 7 moved the Entra ID providers into Microsoft.Data.SqlClient.Extensions.Azure and finds them at run time. The
// containers here log in with a password, so only this test notices when that package is missing.
public class SqlServerEntraAuthenticationTests
{
    [Theory]
    // infra/modules/database-sqlserver.bicep: the running app.
    [InlineData(SqlAuthenticationMethod.ActiveDirectoryManagedIdentity)]
    // .github/workflows/app-deploy.yml: `dotnet ef database update`.
    [InlineData(SqlAuthenticationMethod.ActiveDirectoryDefault)]
    public void The_Entra_authentication_methods_used_in_Azure_have_a_provider(SqlAuthenticationMethod method)
    {
        SqlAuthenticationProvider.GetProvider(method).ShouldNotBeNull();
    }
}
