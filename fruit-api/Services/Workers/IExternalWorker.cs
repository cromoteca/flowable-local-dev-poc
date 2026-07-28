using System.Text.Json;
using FlowableExternalWorkerClient.Rest;

namespace FruitApi.Services.Workers;

public interface IExternalWorker
{
    string Topic { get; }
    Task<List<EngineRestVariable>?> ExecuteAsync(ExternalWorkerAcquireJobResponse job);
}

public abstract class ExternalWorker<TInput> : IExternalWorker
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public abstract string Topic { get; }

    protected virtual TInput MapInput(ExternalWorkerAcquireJobResponse job)
    {
        var dict = job.Variables.ToDictionary(v => v.Name, v => v.Value);
        var json = JsonSerializer.Serialize(dict);
        try
        {
            return JsonSerializer.Deserialize<TInput>(json, JsonOpts)!;
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                $"Failed to map job variables to {typeof(TInput).Name}: {ex.Message}", ex);
        }
    }

    protected abstract Task<List<EngineRestVariable>?> HandleAsync(TInput input);

    public Task<List<EngineRestVariable>?> ExecuteAsync(ExternalWorkerAcquireJobResponse job)
        => HandleAsync(MapInput(job));
}
