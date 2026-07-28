import { Routes } from '@angular/router';

export const routes: Routes = [
  { path: '', redirectTo: 'menu', pathMatch: 'full' },
  {
    path: 'menu',
    loadComponent: () => import('./pages/menu/menu').then(m => m.MenuPage)
  },
  {
    path: 'checkout',
    loadComponent: () => import('./pages/checkout/checkout').then(m => m.CheckoutPage)
  },
  {
    path: 'my-orders',
    loadComponent: () => import('./pages/my-orders/my-orders').then(m => m.MyOrdersPage)
  },
  {
    path: 'barista',
    loadComponent: () => import('./pages/barista/barista').then(m => m.BaristaPage)
  },
  {
    path: 'stockroom',
    loadComponent: () => import('./pages/stockroom/stockroom').then(m => m.StockroomPage)
  }
];
