export interface Fruit {
  id: number;
  name: string;
  color: string;
  emoji: string;
}

export interface RecipeIngredient {
  id: number;
  recipeId: number;
  fruitId: number;
  quantity: number;
  fruit: Fruit;
}

export interface Recipe {
  id: number;
  name: string;
  description: string;
  ingredients: RecipeIngredient[];
}

export type OrderStatus = 'Pending' | 'Accepted' | 'InPreparation' | 'Ready' | 'Completed' | 'Cancelled';
export type OrderItemStatus = 'Pending' | 'InPreparation' | 'Ready';
export type RefillStatus = 'Pending' | 'Fulfilled';

export interface OrderItem {
  id: number;
  orderId: number;
  recipeId: number;
  quantity: number;
  status: OrderItemStatus;
  recipe: Recipe;
}

export interface RefillRequest {
  id: number;
  orderId: number;
  fruitId: number;
  requestedBy: string;
  status: RefillStatus;
  createdAt: string;
  fulfilledAt?: string;
  fulfilledBy?: string;
  fruit: Fruit;
}

export interface Order {
  id: number;
  customerName: string;
  customerEmail: string;
  flowableCaseInstanceId?: string;
  status: OrderStatus;
  assignedTo?: string;
  createdAt: string;
  updatedAt?: string;
  items: OrderItem[];
  refillRequests: RefillRequest[];
}

export interface Stock {
  fruitId: number;
  quantity: number;
  fruit: Fruit;
}

export interface CreateOrderRequest {
  customerName: string;
  customerEmail: string;
  items: { recipeId: number; quantity: number }[];
}

// ── Flowable task models ──────────────────────────────────────────────────────

export interface FlowableVariable {
  name: string;
  type: string;
  value: unknown;
  scope?: string;
}

export interface FlowableTask {
  id: string;
  name: string;
  taskDefinitionKey: string;
  assignee: string | null;
  caseInstanceId: string | null;
  processInstanceId: string | null;
  scopeId: string | null;
  scopeType: string | null;
  variables: FlowableVariable[];
  // enriched client-side
  order?: Order;
}
