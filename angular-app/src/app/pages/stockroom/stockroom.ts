import { Component, OnInit, OnDestroy, inject, signal } from '@angular/core';
import { AuthService } from '../../auth.service';
import { FlowableService } from '../../flowable.service';
import { FlowableTask } from '../../models';
import { Poller } from '../../poller';

@Component({
  selector: 'app-stockroom',
  templateUrl: './stockroom.html',
  styleUrl: './stockroom.scss'
})
export class StockroomPage implements OnInit, OnDestroy {
  private flowable = inject(FlowableService);
  auth = inject(AuthService);

  tasks = signal<FlowableTask[]>([]);
  loading = signal(true);
  error = signal<string | null>(null);
  actionBusy = signal<string | null>(null);

  // A barista requesting a new refill won't otherwise show up here without a manual click.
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
    this.flowable.getGroupTasks('humanTask_provideIngredient', 'stockroom').subscribe({
      next: tasks => { this.tasks.set(tasks); this.loading.set(false); },
      error: () => {
        if (!options.silent) this.error.set('Failed to load tasks.');
        this.loading.set(false);
      }
    });
  }

  fulfill(task: FlowableTask): void {
    this.actionBusy.set(task.id);
    this.flowable.claimAndComplete(task.id, this.auth.username!).subscribe({
      next: () => { this.actionBusy.set(null); this.loadTasks(); this.poller.kick(); },
      error: () => { this.actionBusy.set(null); }
    });
  }

  isBusy(taskId: string): boolean {
    return this.actionBusy() === taskId;
  }

  fruitName(task: FlowableTask): string {
    return task.variables?.find(v => v.name === 'fruitName')?.value as string ?? '?';
  }

  requestedBy(task: FlowableTask): string {
    return task.variables?.find(v => v.name === 'requestedBy')?.value as string ?? '?';
  }

  orderLabel(task: FlowableTask): string {
    return task.order ? `Order #${task.order.id} — ${task.order.customerName}` : `Task ${task.id}`;
  }
}
