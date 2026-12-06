export type OrderStatus = 'Pending' | 'Processing' | 'Shipped' | 'Delivered';

export interface Product {
  id: number;
  name: string;
  sku: string;
  quantityOnHand: number;
  reorderThreshold: number;
  createdAt: string;
  updatedAt: string;
}

export interface OrderItem {
  id: number;
  orderId: number;
  productId: number;
  quantity: number;
  product?: Product;
}

export interface StatusHistory {
  id: number;
  orderId: number;
  oldStatus: OrderStatus;
  newStatus: OrderStatus;
  changedAt: string;
  note: string | null;
}

export interface Order {
  id: number;
  customerName: string;
  status: OrderStatus;
  createdAt: string;
  updatedAt: string;
  items: OrderItem[];
  statusHistory: StatusHistory[];
}

export interface CreateProductDto {
  name: string;
  sku: string;
  quantityOnHand: number;
  reorderThreshold: number;
}

export interface UpdateProductDto {
  name: string;
  sku: string;
  quantityOnHand: number;
  reorderThreshold: number;
}

export interface CreateOrderItemDto {
  productId: number;
  quantity: number;
}

export interface CreateOrderDto {
  customerName: string;
  items: CreateOrderItemDto[];
}

export interface UpdateOrderStatusDto {
  note?: string;
}

export interface Me {
  isAuthenticated: boolean;
  name: string | null;
  roles: string[];
  canView: boolean;
  canManage: boolean;
}

export interface ProductDemandRow {
  productId: number;
  sku: string;
  name: string;
  quantityOnHand: number;
  reorderThreshold: number;
  orderCount: number;
  unitsOrdered: number;
  unitsAwaitingShipment: number;
  daysOfCover: number | null;
  demandRank: number;
}

export interface ImportedRow {
  row: number;
  sku: string;
  action: string;
  previousQuantity: number | null;
  newQuantity: number;
}

export interface RejectedRow {
  row: number;
  sku: string | null;
  errors: string[];
}

export interface ImportResult {
  importId: number;
  fileName: string;
  totalRows: number;
  inserted: number;
  updated: number;
  unchanged: number;
  rejected: number;
  netQuantityChange: number;
  applied: ImportedRow[];
  errors: RejectedRow[];
}

export interface ImportBatch {
  id: number;
  fileName: string;
  uploadedBy: string;
  uploadedAt: string;
  totalRows: number;
  insertedCount: number;
  updatedCount: number;
  unchangedCount: number;
  rejectedCount: number;
  netQuantityChange: number;
}

export interface ExportFile {
  /** "2026/12/orders-20261206-141502-1a2b3c4d.csv" */
  name: string;
  sizeBytes: number;
  createdAt: string;
}

export interface OrderAttachment {
  id: number;
  orderId: number;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  uploadedBy: string;
  uploadedAt: string;
}
