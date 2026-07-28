using System.Net.Http.Headers;
using FlowableExternalWorkerClient.Rest;
using FruitApi.Services.Workers;
using Microsoft.Extensions.Options;

namespace FruitApi.Services;

public class ExternalWorkerService(
    IOptions<FlowableOptions> opts,
    FlowableTokenProvider tokenProvider,
    IEnumerable<IExternalWorker> workers,
    ILogger<ExternalWorkerService> logger) : IHostedService
{
    private const string WorkerId = "fruit-api";

    private CancellationTokenSource? _cts;
    private readonly List<Task> _loops = new();

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var ct = _cts.Token;

        foreach (var worker in workers)
            _loops.Add(PollAsync(worker, ct));

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _cts?.Cancel();
        try { await Task.WhenAll(_loops).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
    }

    private async Task PollAsync(IExternalWorker worker, CancellationToken ct)
    {
        FlowableExternalWorkerRestClient? client = null;
        string? currentToken = null;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Recreate the client only when the token changes (i.e. after each refresh).
                var token = await tokenProvider.GetTokenAsync();
                if (token != currentToken)
                {
                    currentToken = token;
                    client = new FlowableExternalWorkerRestClient(
                        flowableHost: opts.Value.BaseUrl,
                        workerId: WorkerId,
                        authentication: new AuthenticationHeaderValue("Bearer", token));
                }

                var jobs = await client!.AcquireJobs(
                    worker.Topic, lockDuration: "PT1M", numberOfTasks: 1,
                    numberOfRetries: 3, workerId: WorkerId, scopeType: null);

                if (jobs.Count > 0)
                {
                    foreach (var job in jobs)
                        await ExecuteJobAsync(client, worker, job);
                }
                else
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "External worker poll failed for {Topic}, retrying in 10 s", worker.Topic);
                await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            }
        }
    }

    private async Task ExecuteJobAsync(FlowableExternalWorkerRestClient client, IExternalWorker worker, ExternalWorkerAcquireJobResponse job)
    {
        try
        {
            var outputVars = await worker.ExecuteAsync(job);
            await client.CompleteJob(job.Id, outputVars, workerId: WorkerId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "External worker job {JobId} on topic {Topic} failed", job.Id, worker.Topic);
            await client.FailJob(job.Id, ex.Message, errorDetails: null,
                retries: 2, retryTimeout: "PT10S", workerId: WorkerId);
        }
    }
}
