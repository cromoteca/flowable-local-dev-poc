using FruitApi.Models;

namespace FruitApi.Services;

/// <summary>
/// Reads Flowable case state and populates the [NotMapped] status fields on order entities.
/// Flowable is the single source of truth for all lifecycle state — nothing is persisted in the BFF's DB.
/// </summary>
public class CaseStatusReader(FlowableService flowable, ILogger<CaseStatusReader> logger)
{
    public async Task PopulateAsync(Order order)
    {
        if (string.IsNullOrEmpty(order.FlowableCaseInstanceId)) return;
        try { await PopulateSingleAsync(order); }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read Flowable status for order {Id} (case {CaseId})",
                order.Id, order.FlowableCaseInstanceId);
        }
    }

    public Task PopulateAsync(List<Order> orders)
    {
        var withCase = orders.Where(o => !string.IsNullOrEmpty(o.FlowableCaseInstanceId)).ToList();
        return withCase.Count == 0 ? Task.CompletedTask : Task.WhenAll(withCase.Select(PopulateAsync));
    }

    private async Task PopulateSingleAsync(Order order)
    {
        var caseId = order.FlowableCaseInstanceId!;

        // Milestones are the authoritative status signal — they work for both active and completed cases.
        // The CMMN model sets a case variable with the milestone name when each is reached
        // (flowable:milestoneVariable), but the historic milestone API is more reliable.
        var milestones = await flowable.GetReachedMilestoneNamesAsync(caseId);
        order.Status = DeriveOrderStatus(milestones);

        // AssignedTo: read from the case variable set when the barista accepts the order
        var vars = await flowable.GetCaseVariablesAsync(caseId);
        vars.TryGetValue("assignedBarista", out var assignedBarista);
        order.AssignedTo = assignedBarista;

        foreach (var item in order.Items)
            item.Status = DeriveItemStatus(order.Status);

        if (order.RefillRequests.Count > 0)
            await PopulateRefillStatusesAsync(caseId, order.RefillRequests);
    }

    private async Task PopulateRefillStatusesAsync(string caseId, List<RefillRequest> refills)
    {
        // Each refill request corresponds to one repetition of processTask_handleRefill.
        // We match by creation order — oldest refill maps to earliest fulfilment.
        var fulfilments = await flowable.GetRefillFulfilmentsAsync(caseId);
        var sorted = refills.OrderBy(r => r.CreatedAt).ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            if (i < fulfilments.Count)
            {
                sorted[i].Status      = RefillStatus.Fulfilled;
                sorted[i].FulfilledBy = fulfilments[i].FulfilledBy;
                sorted[i].FulfilledAt = fulfilments[i].FulfilledAt;
            }
        }
    }

    private static OrderStatus DeriveOrderStatus(HashSet<string> milestones) => milestones switch
    {
        _ when milestones.Contains("Completed")      => OrderStatus.Completed,
        _ when milestones.Contains("Ready")          => OrderStatus.Ready,
        _ when milestones.Contains("In Preparation") => OrderStatus.InPreparation,
        _ when milestones.Contains("Order Accepted") => OrderStatus.Accepted,
        _                                            => OrderStatus.Pending
    };

    private static OrderItemStatus DeriveItemStatus(OrderStatus orderStatus) => orderStatus switch
    {
        OrderStatus.InPreparation                         => OrderItemStatus.InPreparation,
        OrderStatus.Ready or OrderStatus.Completed        => OrderItemStatus.Ready,
        _                                                 => OrderItemStatus.Pending
    };
}
