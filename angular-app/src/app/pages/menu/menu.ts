import { Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiService } from '../../api.service';
import { AuthService } from '../../auth.service';
import { CartService } from '../../cart.service';
import { Recipe } from '../../models';

@Component({
  selector: 'app-menu',
  imports: [RouterLink],
  templateUrl: './menu.html',
  styleUrl: './menu.scss'
})
export class MenuPage implements OnInit {
  private api = inject(ApiService);
  private cart = inject(CartService);
  auth = inject(AuthService);

  recipes = signal<Recipe[]>([]);
  loading = signal(false);
  error = signal<string | null>(null);

  cartItems = this.cart.items;
  cartCount = this.cart.count;

  ngOnInit(): void {
    if (!this.auth.isAuthenticated) return;
    this.loading.set(true);
    this.api.listRecipes().subscribe({
      next: recipes => { this.recipes.set(recipes); this.loading.set(false); },
      error: () => { this.error.set('Could not load the menu. Is the API running?'); this.loading.set(false); }
    });
  }

  quantityInCart(recipeId: number): number {
    return this.cartItems().find(i => i.recipe.id === recipeId)?.quantity ?? 0;
  }

  add(recipe: Recipe): void {
    this.cart.add(recipe);
  }

  decrease(recipeId: number): void {
    this.cart.setQuantity(recipeId, this.quantityInCart(recipeId) - 1);
  }
}
