using Xunit;

namespace FruitApi.Tests;

/// <summary>
/// Collection definition — shared once across ALL test classes.
/// Deploys the juiceBarOrder, ingredientRefill, orderPreparation, and ordersNotify
/// definitions, plus the OAuth2 client registration ordersNotify needs, to Flowable Work
/// DEV before any tests execute. Uses ICollectionFixture so only one instance is created
/// regardless of how many test classes depend on it.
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
        await flowable.DeployFileAsync("/service-registry-api/service-repository/deployments", Path.Combine(ModelDir, "service-ordersNotify.service"));
        await flowable.DeployFileAsync("/process-api/repository/deployments", Path.Combine(ModelDir, "orderPreparation.bpmn"));

        // ordersNotify's "OAuth2 client" authorization needs this registration to exist in
        // Flowable Work's own DB (not a Spring property — see FlowableTestClient.EnsureClientRegistrationAsync).
        // A fresh stack has none, so orderPreparation's notify step 400s on first run without this.
        // Token URI is the container-internal Keycloak address (flowable-work calls it from inside Docker).
        await flowable.EnsureClientRegistrationAsync(
            registrationKey: "fruit-api-service",
            clientId: "flowable-work-service",
            clientSecret: "flowable-work-service-secret",
            tokenUri: "http://keycloak:8080/realms/juice-bar/protocol/openid-connect/token");
    }

    public Task DisposeAsync() => Task.CompletedTask;
}
