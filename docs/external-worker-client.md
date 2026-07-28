# Flowable.ExternalWorkerClient — API Reference

NuGet: `Flowable.ExternalWorkerClient` v0.0.1  
Source: https://github.com/flowable/flowable-external-client.net  
Namespace: `FlowableExternalWorkerClient.Rest`

## FlowableExternalWorkerRestClient

### Constructor

```csharp
new FlowableExternalWorkerRestClient(
    string flowableHost,          // e.g. "http://flowable-work:8080"
    string workerId,              // identifies this worker instance
    AuthenticationHeaderValue? authentication = null,
    IHttpClientCustomizer? customizer = null)
```

### AcquireJobs

```csharp
Task<List<ExternalWorkerAcquireJobResponse>> AcquireJobs(
    string topic,
    string lockDuration,      // ISO 8601 duration, e.g. "PT1M"
    int numberOfTasks = 1,
    int numberOfRetries = 5,
    string? workerId = null,  // falls back to constructor workerId
    string? scopeType = null) // null = all engines; "cmmn" or "bpmn" to restrict
```

Returns empty list when no jobs are available (do not treat as error — just delay and retry).

### CompleteJob

```csharp
Task CompleteJob(
    string jobId,
    List<EngineRestVariable>? variables = null,  // output variables passed back to the process/case
    string? workerId = null)
```

### FailJob

```csharp
Task FailJob(
    string jobId,
    string? errorMessage = null,
    string? errorDetails = null,
    int? retries = null,
    string? retryTimeout = null,  // ISO 8601, e.g. "PT10S"
    string? workerId = null)
```

### JobWithBpmnError

```csharp
Task JobWithBpmnError(
    string jobId,
    List<EngineRestVariable>? variables = null,
    string? errorCode = null,
    string? workerId = null)
```

### JobWithCmmnTerminate

```csharp
Task JobWithCmmnTerminate(
    string jobId,
    List<EngineRestVariable>? variables = null,
    string? workerId = null)
```

---

## EngineRestVariable

```csharp
new EngineRestVariable(
    string name,
    string type,      // "string" | "integer" | "boolean" | "double" | "long" | "date"
    object? value,
    string? valueUrl = null)
```

**Input variables** on `ExternalWorkerAcquireJobResponse.Variables` use the same type.  
Read with: `job.Variables.FirstOrDefault(v => v.Name == "foo")?.Value`  
Cast value: `(string?)v.Value`, `(long?)v.Value`, etc.

---

## ExternalWorkerAcquireJobResponse

Inherits `ExternalWorkerJobResponse`. Key fields:

| Field | Type | Notes |
|---|---|---|
| `Id` | `string` | Job ID — pass to Complete/Fail |
| `ProcessInstanceId` | `string?` | Set for BPMN jobs |
| `ScopeId` | `string?` | Set for CMMN jobs (case instance id) |
| `ScopeType` | `string?` | `"cmmn"` or null for BPMN |
| `ElementId` | `string` | Service task definition id |
| `ElementName` | `string` | Service task name |
| `Variables` | `List<EngineRestVariable>` | Input variables |

---

## Usage pattern in ExternalWorkerService

```csharp
// Polling loop (see ExternalWorkerService.cs PollAsync)
var jobs = await client.AcquireJobs(topic, lockDuration: "PT1M", numberOfTasks: 1, ...);
// jobs is empty when nothing available — delay and retry

// Complete with output variables
await client.CompleteJob(job.Id, new List<EngineRestVariable>
{
    new("claimSucceeded", "boolean", true),
    new("missingFruits",  "string",  "Apple, Mango")
}, workerId: WorkerId);
```

---

## Variable type strings

| C# type | Flowable type string |
|---|---|
| `string` | `"string"` |
| `int` / `long` | `"integer"` |
| `bool` | `"boolean"` |
| `double` | `"double"` |
| `DateTime` | `"date"` |
