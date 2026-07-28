namespace FruitApi.Tests;

public static class TestSettings
{
    public static string FruitApiUrl =>
        Environment.GetEnvironmentVariable("FRUITAPI_URL") ?? "http://localhost:8090";

    public static string FlowableUrl =>
        Environment.GetEnvironmentVariable("FLOWABLE_URL") ?? "http://localhost:8080";

    public static string KeycloakUrl =>
        Environment.GetEnvironmentVariable("KEYCLOAK_URL") ?? "http://localhost:8180";

    // Flowable admin — used by FlowableTestClient for state assertions and teardown
    public static string FlowableUsername =>
        Environment.GetEnvironmentVariable("FLOWABLE_USERNAME") ?? "admin";

    public static string FlowablePassword =>
        Environment.GetEnvironmentVariable("FLOWABLE_PASSWORD") ?? "test";

    // Keycloak users — used by FruitApiClient and FlowableTestClient for auth flows
    public static string CustomerUsername  => "customer1";
    public static string CustomerPassword  => "test";
    public static string Customer2Username => "customer2";
    public static string Customer2Password => "test";
    public static string BaristaUsername   => "barista1";
    public static string BaristaPassword   => "test";
    public static string Barista2Username  => "barista2";
    public static string Barista2Password  => "test";
    public static string StockroomUsername => "stockroom1";
    public static string StockroomPassword => "test";
    public static string ManagerUsername   => "manager1";
    public static string ManagerPassword   => "test";
}
