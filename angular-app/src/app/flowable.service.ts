import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, catchError, forkJoin, map, of, switchMap } from 'rxjs';
import { FlowableTask, FlowableVariable, Order } from './models';
import { ApiService } from './api.service';

interface TaskListResponse { data: FlowableTask[]; }

@Injectable({ providedIn: 'root' })
export class FlowableService {
  private http = inject(HttpClient);
  private api = inject(ApiService);

  // ── Task queries ─────────────────────────────────────────────────────────

  /** Tasks visible to a candidate group (e.g. accept-order tasks for baristas). */
  getGroupTasks(taskDefinitionKey: string, candidateGroup: string): Observable<FlowableTask[]> {
    return this.http
      .get<TaskListResponse>(
        `/process-api/runtime/tasks?taskDefinitionKey=${taskDefinitionKey}&candidateGroup=${candidateGroup}&includeProcessVariables=true`
      )
      .pipe(
        map(r => r.data),
        switchMap(tasks => this.enrichWithOrders(tasks))
      );
  }

  /** Tasks assigned to a specific user (e.g. prepare-order for a barista). */
  getAssigneeTasks(taskDefinitionKey: string, assignee: string): Observable<FlowableTask[]> {
    return this.http
      .get<TaskListResponse>(
        `/process-api/runtime/tasks?taskDefinitionKey=${taskDefinitionKey}&assignee=${encodeURIComponent(assignee)}&includeProcessVariables=true`
      )
      .pipe(
        map(r => r.data),
        switchMap(tasks => this.enrichWithOrders(tasks))
      );
  }

  // ── Task actions ──────────────────────────────────────────────────────────

  /** Claims a task to the given assignee then completes it. */
  claimAndComplete(taskId: string, username: string): Observable<void> {
    return this.claimTask(taskId, username).pipe(
      switchMap(() => this.completeTask(taskId))
    );
  }

  claimTask(taskId: string, username: string): Observable<void> {
    return this.postTaskAction(taskId, { action: 'claim', assignee: username });
  }

  completeTask(taskId: string): Observable<void> {
    return this.postTaskAction(taskId, { action: 'complete' });
  }

  // ── Case variable operations ──────────────────────────────────────────────

  getCaseVariables(caseInstanceId: string): Observable<FlowableVariable[]> {
    return this.http.get<FlowableVariable[]>(
      `/cmmn-api/cmmn-runtime/case-instances/${caseInstanceId}/variables`
    );
  }

  setCaseVariables(caseInstanceId: string, vars: { name: string; value: unknown; type?: string }[]): Observable<void> {
    return this.http.put<void>(
      `/cmmn-api/cmmn-runtime/case-instances/${caseInstanceId}/variables`,
      vars.map(v => ({ name: v.name, value: v.value, type: v.type ?? 'string' }))
    );
  }

  // ── Convenience composite actions ─────────────────────────────────────────

  /** Accept an order: claim the CMMN accept task, set assignedBarista, then complete it.
   * Claim must happen first — Flowable only allows case-instance variable access to users
   * already involved in the case (e.g. the assignee of one of its tasks), and claiming is
   * what makes the barista involved. */
  acceptOrder(task: FlowableTask, username: string): Observable<void> {
    const caseId = this.getCaseIdFromTask(task)!;
    return this.claimTaskCmmn(task.id, username).pipe(
      switchMap(() => this.setCaseVariables(caseId, [{ name: 'assignedBarista', value: username }])),
      switchMap(() => this.completeTaskCmmn(task.id))
    );
  }

  /** Complete the prepare-order task. Its completion is the CMMN entry sentry for the Ready
   * milestone and the notify-order-ready worker, so no separate trigger is needed. */
  markOrderReady(task: FlowableTask): Observable<void> {
    return this.completeTask(task.id);
  }

  /** Request a fruit refill: claim, set case vars, then complete the repeatable
   * "Request Refill" CMMN task (candidateGroups="barista"). Its completion is the entry
   * sentry for the refill subprocess. */
  requestRefill(caseId: string, fruitName: string, requestedBy: string): Observable<void> {
    return this.findCmmnTask(caseId, 'humanTask_requestRefill').pipe(
      switchMap(taskId => {
        if (!taskId) return of(undefined as void);
        return this.claimTaskCmmn(taskId, requestedBy).pipe(
          switchMap(() => this.setCaseVariables(caseId, [
            { name: 'fruitName', value: fruitName },
            { name: 'requestedBy', value: requestedBy }
          ])),
          switchMap(() => this.completeTaskCmmn(taskId))
        );
      })
    );
  }

  // ── Helpers ───────────────────────────────────────────────────────────────

  getCaseIdFromTask(task: FlowableTask): string | null {
    if (task.scopeType === 'cmmn' && task.scopeId) return task.scopeId;
    return task.caseInstanceId ?? task.order?.flowableCaseInstanceId ?? null;
  }

  private postTaskAction(taskId: string, body: object): Observable<void> {
    // Try process-api first; CMMN tasks fall back to cmmn-api
    return this.http.post<void>(`/process-api/runtime/tasks/${taskId}`, body).pipe(
      catchError((err) => {
        const msg: string = err?.error?.message ?? err?.message ?? '';
        if (msg.toLowerCase().includes('cmmn')) {
          return this.http.post<void>(`/cmmn-api/cmmn-runtime/tasks/${taskId}`, body);
        }
        throw err;
      })
    );
  }

  /** Finds the first available direct CMMN task matching a definition key within a case.
   * Queries cmmn-api directly (not process-api) — process-api's caseInstanceId filter does
   * not reliably scope to a single case for CMMN-scoped tasks. */
  private findCmmnTask(caseInstanceId: string, taskDefinitionKey: string): Observable<string | null> {
    return this.http
      .get<TaskListResponse>(
        `/cmmn-api/cmmn-runtime/tasks?caseInstanceId=${caseInstanceId}&taskDefinitionKey=${taskDefinitionKey}`
      )
      .pipe(map(r => r.data[0]?.id ?? null));
  }

  private claimTaskCmmn(taskId: string, username: string): Observable<void> {
    return this.http.post<void>(`/cmmn-api/cmmn-runtime/tasks/${taskId}`, { action: 'claim', assignee: username });
  }

  private completeTaskCmmn(taskId: string): Observable<void> {
    return this.http.post<void>(`/cmmn-api/cmmn-runtime/tasks/${taskId}`, { action: 'complete' });
  }

  /** After fetching tasks, load the associated Order from the Fruit API for each. */
  private enrichWithOrders(tasks: FlowableTask[]): Observable<FlowableTask[]> {
    if (tasks.length === 0) return of([]);

    const enriched$ = tasks.map(task => {
      const fromVars = this.extractOrderIdFromVariables(task.variables);
      const orderId$ = fromVars !== null ? of(fromVars) : this.extractOrderIdFromCase(task);
      return orderId$.pipe(
        switchMap(orderId => orderId === null ? of(task) : this.api.getOrder(orderId).pipe(
          map(order => ({ ...task, order })),
          catchError(() => of(task))
        ))
      );
    });

    return forkJoin(enriched$);
  }

  private extractOrderIdFromVariables(variables: FlowableVariable[]): number | null {
    const v = variables?.find(v => v.name === 'orderId');
    if (v?.value !== undefined && v.value !== null) {
      const n = Number(v.value);
      return isNaN(n) ? null : n;
    }
    return null;
  }

  /** Reads case variables to resolve the order behind a CMMN-scoped task. Works even before the
   * task is claimed, because juiceBarOrder.cmmn declares "barista"/"stockroom" as case-level
   * participant groups (flowable:participant-groups on the casePlanModel) — Flowable grants
   * participants read access to the case from the moment it starts, unlike task candidates. */
  private extractOrderIdFromCase(task: FlowableTask): Observable<number | null> {
    const caseId = task.scopeType === 'cmmn' ? task.scopeId : null;
    if (!caseId) return of(null);
    return this.getCaseVariables(caseId).pipe(
      map(vars => this.extractOrderIdFromVariables(vars)),
      catchError(() => of(null))
    );
  }
}
