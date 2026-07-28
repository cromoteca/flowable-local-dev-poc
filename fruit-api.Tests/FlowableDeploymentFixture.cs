using Xunit;

namespace FruitApi.Tests;

/// <summary>
/// Collection definition — shared once across ALL test classes.
/// Deploys the juiceBarOrder, ingredientRefill, and orderPreparation definitions to
/// Flowable Work DEV before any tests execute. Uses ICollectionFixture so only one
/// instance is created regardless of how many test classes depend on it.
/// </summary>
[CollectionDefinition("FlowableDeployment")]
public class FlowableDeploymentCollection : ICollectionFixture<FlowableDeploymentFixture> { }

public class FlowableDeploymentFixture : IAsyncLifetime
{
    // AppContext.BaseDirectory = fruit-api.Tests/bin/Debug|Release/net9.0/
    // Four levels up lands at the solution root.
    private static readonly string ModelDir = Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "../../../../model-repository/runtime"));

    public async Task InitializeAsync()
    {
        var flowable = await FlowableTestClient.ForAdminAsync();

        // Always redeploy so model file changes are picked up without manual intervention.
        await flowable.DeployFileAsync("/cmmn-api/cmmn-repository/deployments", Path.Combine(ModelDir, "juiceBarOrder.cmmn"));
        await flowable.DeployFileAsync("/process-api/repository/deployments", Path.Combine(ModelDir, "ingredientRefill.bpmn"));
        await flowable.DeployFileAsync("/process-api/repository/deployments", Path.Combine(ModelDir, "orderPreparation.bpmn"));
    }

    public Task DisposeAsync() => Task.CompletedTask;
}
