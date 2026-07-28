import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { CreateOrderRequest, Order, Recipe, Stock } from './models';

@Injectable({ providedIn: 'root' })
export class ApiService {
  private http = inject(HttpClient);

  listRecipes(): Observable<Recipe[]> {
    return this.http.get<Recipe[]>('/api/recipes');
  }

  listOrders(status?: string): Observable<Order[]> {
    const params: Record<string, string> = {};
    if (status) params['status'] = status;
    return this.http.get<Order[]>('/api/orders', { params });
  }

  getOrder(id: number): Observable<Order> {
    return this.http.get<Order>(`/api/orders/${id}`);
  }

  createOrder(body: CreateOrderRequest): Observable<Order> {
    return this.http.post<Order>('/api/orders', body);
  }

  completeOrder(id: number): Observable<Order> {
    return this.http.post<Order>(`/api/orders/${id}/complete`, {});
  }

  /** Creates the DB record for a refill request; the caller triggers the UEL in Flowable. */
  requestRefill(orderId: number, fruitId: number): Observable<unknown> {
    return this.http.post(`/api/orders/${orderId}/refill-requests`, {}, { params: { fruitId } });
  }

  listStock(): Observable<Stock[]> {
    return this.http.get<Stock[]>('/api/stock');
  }
}
