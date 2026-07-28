import { Component, OnInit, OnDestroy, inject, signal } from '@angular/core';
import { ApiService } from '../../api.service';
import { AuthService } from '../../auth.service';
import { FlowableService } from '../../flowable.service';
import { FlowableTask, Order } from '../../models';
import { Poller } from '../../poller';
import { concat, forkJoin } from 'rxjs';
import { switchMap } from 'rxjs/operators';

@Component({
  selector: 'app-barista',
  templateUrl: './barista.html',
  styleUrl: './barista.scss'
})
export class BaristaPage implements OnInit, OnDestroy {
  private flowable = inject(FlowableService);
  private api = inject(ApiService);
  auth = inject(AuthService);

  pendingTasks = signal<FlowableTask[]>([]);
  myTasks = signal<FlowableTask[]>([]);
  loading = signal(true);
  error = signal<string | null>(null);
  actionBusy = signal<string | null>(null);

  // Other users (stockroom fulfilling a refill, another barista, etc.) can change what belongs
  // in this list without this page ever knowing. A slow heartbeat catches that eventually; a
  // fast burst after any action here makes the common case (something I just triggered
  // resolving within seconds) feel instant.
  private poller = new Poller(() => {
    if (!this.actionBusy()) this.loadTasks({ silent: true });
  });

  ngOnInit(): void {
    if (!this.auth.isAuthenticated) return;
    this.loadTasks();
    this.poller.start();
  }

  ngOnDestroy(): void {
    this.poller.stop();
  }

  loadTasks(options: { silent?: boolean } = {}): void {
    if (!options.silent) {
      this.loading.set(true);
      this.error.set(null);
    }
    const username = this.auth.username!;

    forkJoin({
      pending: this.flowable.getGroupTasks('humanTask_acceptOrder', 'barista'),
      prepare: this.flowable.getAssigneeTasks('humanTask_prepareOrder', username),
      unavailable: this.flowable.getAssigneeTasks('humanTask_ingredientsUnavailable', username)
    }).subscribe({
      next: ({ pending, prepare, unavailable }) => {
        this.pendingTasks.set(pending);
        this.myTasks.set([...prepare, ...unavailable]);
        this.loading.set(false);
      },
      error: () => {
        if (!options.silent) this.error.set('Failed to load tasks.');
        this.loading.set(false);
      }
    });
  }

  accept(task: FlowableTask): void {
    this.actionBusy.set(task.id);
    this.flowable.acceptOrder(task, this.auth.username!).subscribe({
      // The attempt-claim worker picks this up asynchronously — burst-poll until it resolves.
      next: () => { this.actionBusy.set(null); this.loadTasks(); this.poller.kick(); },
      error: () => { this.actionBusy.set(null); }
    });
  }

  markReady(task: FlowableTask): void {
    this.actionBusy.set(task.id);
    this.flowable.markOrderReady(task).subscribe({
      next: () => { this.actionBusy.set(null); this.loadTasks(); },
      error: () => { this.actionBusy.set(null); }
    });
  }

  retryAfterRefill(task: FlowableTask): void {
    this.actionBusy.set(task.id);
    this.flowable.completeTask(task.id).subscribe({
      // Same asynchronous claim re-check as accept() above.
      next: () => { this.actionBusy.set(null); this.loadTasks(); this.poller.kick(); },
      error: () => { this.actionBusy.set(null); }
    });
  }

  getFruitsForOrder(order: Order): { id: number; name: string; emoji: string }[] {
    const seen = new Set<number>();
    const fruits: { id: number; name: string; emoji: string }[] = [];
    for (const item of order.items) {
      for (const ing of item.recipe.ingredients) {
        if (!seen.has(ing.fruit.id)) {
          seen.add(ing.fruit.id);
          fruits.push({ id: ing.fruit.id, name: ing.fruit.name, emoji: ing.fruit.emoji });
        }
      }
    }
    return fruits;
  }

  isUnavailableTask(task: FlowableTask): boolean {
    return task.taskDefinitionKey === 'humanTask_ingredientsUnavailable';
  }

  isBusy(taskId: string): boolean {
    return this.actionBusy() === taskId;
  }

  getMissingFruits(task: FlowableTask): string {
    return task.variables?.find(v => v.name === 'missingFruits')?.value as string ?? '';
  }

  getMissingFruitObjects(task: FlowableTask): { id: number; name: string; emoji: string }[] {
    const missingStr = this.getMissingFruits(task);
    if (!missingStr || !task.order) return [];
    const missingNames = missingStr.split(',').map(p => p.trim().split(' (')[0].trim().toLowerCase());
    return this.getFruitsForOrder(task.order).filter(f => missingNames.includes(f.name.toLowerCase()));
  }

  hasAlreadyRequestedRefills(task: FlowableTask): boolean {
    const missing = this.getMissingFruitObjects(task);
    if (missing.length === 0 || !task.order) return false;
    const pendingIds = new Set(
      (task.order.refillRequests ?? []).filter(r => r.status === 'Pending').map(r => r.fruitId)
    );
    return missing.every(f => pendingIds.has(f.id));
  }

  requestAllMissingRefills(task: FlowableTask): void {
    const missing = this.getMissingFruitObjects(task);
    if (missing.length === 0 || !task.order) return;
    const caseId = this.flowable.getCaseIdFromTask(task)!;
    this.actionBusy.set(task.id);
    const requests$ = missing.map(fruit =>
      this.api.requestRefill(task.order!.id, fruit.id).pipe(
        switchMap(() => this.flowable.requestRefill(caseId, fruit.name, this.auth.username!))
      )
    );
    concat(...requests$).subscribe({
      // Hands off to stockroom next — burst-poll so their fulfillment shows up here quickly.
      complete: () => { this.actionBusy.set(null); this.loadTasks(); this.poller.kick(); },
      error: () => { this.actionBusy.set(null); }
    });
  }

  orderLabel(task: FlowableTask): string {
    if (task.order) return `Order #${task.order.id} — ${task.order.customerName}`;
    // Should be rare — enrichment only fails here if the order lookup itself errors out.
    return 'New order — accept to see details';
  }
}
