import { Injectable, computed, signal } from '@angular/core';
import { Recipe } from './models';

export interface CartItem {
  recipe: Recipe;
  quantity: number;
}

@Injectable({ providedIn: 'root' })
export class CartService {
  private _items = signal<CartItem[]>([]);

  readonly items = this._items.asReadonly();
  readonly count = computed(() => this._items().reduce((sum, i) => sum + i.quantity, 0));

  add(recipe: Recipe): void {
    this._items.update(items => {
      const existing = items.find(i => i.recipe.id === recipe.id);
      if (existing) {
        return items.map(i => i.recipe.id === recipe.id ? { ...i, quantity: i.quantity + 1 } : i);
      }
      return [...items, { recipe, quantity: 1 }];
    });
  }

  setQuantity(recipeId: number, quantity: number): void {
    if (quantity <= 0) {
      this._items.update(items => items.filter(i => i.recipe.id !== recipeId));
      return;
    }
    this._items.update(items =>
      items.map(i => i.recipe.id === recipeId ? { ...i, quantity } : i)
    );
  }

  clear(): void {
    this._items.set([]);
  }
}
