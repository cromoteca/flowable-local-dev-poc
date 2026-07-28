import { Component, OnInit, OnDestroy, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../../api.service';
import { AuthService } from '../../auth.service';
import { Order, OrderStatus } from '../../models';
import { Poller } from '../../poller';

const STATUS_LABELS: Record<OrderStatus, string> = {
  Pending: 'Pending',
  Accepted: 'Accepted',
  InPreparation: 'In Preparation',
  Ready: 'Ready for pickup! 🎉',
  Completed: 'Completed',
  Cancelled: 'Cancelled'
};

const STATUS_CLASSES: Record<OrderStatus, string> = {
  Pending: 'pending',
  Accepted: 'accepted',
  InPreparation: 'in-preparation',
  Ready: 'ready',
  Completed: 'completed',
  Cancelled: 'cancelled'
};

@Component({
  selector: 'app-my-orders',
  imports: [FormsModule],
  templateUrl: './my-orders.html',
  styleUrl: './my-orders.scss'
})
export class MyOrdersPage implements OnInit, OnDestroy {
  private api = inject(ApiService);
  auth = inject(AuthService);

  orders = signal<Order[]>([]);
  loading = signal(false);
  searched = signal(false);
  error = signal<string | null>(null);
  collectingId = signal<number | null>(null);

  // Status changes (barista/stockroom actions) happen on someone else's screen entirely — poll
  // quietly instead of requiring a manual reload to notice "Ready for pickup".
  private poller = new Poller(() => {
    if (this.collectingId() === null) this.load({ silent: true });
  });

  ngOnInit(): void {
    // Auto-load orders for authenticated customers
    if (this.auth.isAuthenticated) {
      this.load();
      this.poller.start();
    }
  }

  ngOnDestroy(): void {
    this.poller.stop();
  }

  load(options: { silent?: boolean } = {}): void {
    if (!options.silent) {
      this.loading.set(true);
      this.error.set(null);
    }
    this.searched.set(true);
    this.api.listOrders().subscribe({
      next: orders => { this.orders.set(orders); this.loading.set(false); },
      error: () => {
        if (!options.silent) this.error.set('Failed to load orders. Please try again.');
        this.loading.set(false);
      }
    });
  }

  collectOrder(orderId: number): void {
    this.collectingId.set(orderId);
    this.api.completeOrder(orderId).subscribe({
      next: () => { this.collectingId.set(null); this.load(); },
      error: () => { this.collectingId.set(null); }
    });
  }

  statusLabel(status: OrderStatus): string { return STATUS_LABELS[status] ?? status; }
  statusClass(status: OrderStatus): string { return STATUS_CLASSES[status] ?? ''; }
  formatDate(iso: string): string { return new Date(iso).toLocaleString(); }
}
