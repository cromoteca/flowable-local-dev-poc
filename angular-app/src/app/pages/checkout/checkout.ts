import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ApiService } from '../../api.service';
import { AuthService } from '../../auth.service';
import { CartService } from '../../cart.service';
import { Order } from '../../models';

@Component({
  selector: 'app-checkout',
  imports: [FormsModule, RouterLink],
  templateUrl: './checkout.html',
  styleUrl: './checkout.scss'
})
export class CheckoutPage {
  private api = inject(ApiService);
  private cart = inject(CartService);
  auth = inject(AuthService);

  cartItems = this.cart.items;

  name = this.auth.fullName ?? '';
  email = this.auth.email ?? '';
  submitting = signal(false);
  error = signal<string | null>(null);
  placedOrder = signal<Order | null>(null);

  get totalItems(): number {
    return this.cartItems().reduce((sum, i) => sum + i.quantity, 0);
  }

  get canSubmit(): boolean {
    return this.name.trim().length > 0
      && this.email.trim().length > 0
      && this.cartItems().length > 0
      && !this.submitting();
  }

  submit(): void {
    if (!this.canSubmit) return;
    this.submitting.set(true);
    this.error.set(null);

    this.api.createOrder({
      customerName: this.name.trim(),
      customerEmail: this.email.trim(),
      items: this.cartItems().map(i => ({ recipeId: i.recipe.id, quantity: i.quantity }))
    }).subscribe({
      next: order => {
        this.placedOrder.set(order);
        this.cart.clear();
        this.submitting.set(false);
      },
      error: () => {
        this.error.set('Failed to place your order. Please try again.');
        this.submitting.set(false);
      }
    });
  }
}
