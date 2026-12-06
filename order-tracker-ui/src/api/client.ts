import type {
  Product,
  Order,
  StatusHistory,
  CreateProductDto,
  UpdateProductDto,
  CreateOrderDto,
  UpdateOrderStatusDto,
  OrderStatus,
  Me,
  ProductDemandRow,
  ImportResult,
  ImportBatch,
  ExportFile,
  OrderAttachment,
} from '../types';
import { track } from './activity';

const BASE = (import.meta.env.VITE_API_URL || 'http://localhost:5239') + '/api';

const UNAVAILABLE = "Can't reach the server right now. Please try again in a moment.";

export class ApiError extends Error {
  readonly status: number;
  readonly code: string | undefined;

  constructor(message: string, status: number, code?: string) {
    super(message);
    this.status = status;
    this.code = code;
  }
}

// Supplied by AuthProvider: a bearer token in Azure, a dev role header locally, or nothing.
let authHeaders: () => Promise<Record<string, string>> = async () => ({});

export function setAuthHeaderProvider(provider: () => Promise<Record<string, string>>) {
  authHeaders = provider;
}

const wait = (ms: number) => new Promise(resolve => setTimeout(resolve, ms));

// Reads are safe to repeat, so they ride out a cold start: the API answers 503 while its
// database resumes, and the hosting proxy can answer 502/504 while a container starts.
const RETRY_STATUSES = [502, 503, 504];
const MAX_ATTEMPTS = 10;
const RETRY_DELAY_MS = 6000;

async function send(url: string, init: RequestInit = {}): Promise<Response> {
  const canRetry = (init.method ?? 'GET') === 'GET';

  return track(async markSlow => {
    for (let attempt = 1; ; attempt++) {
      const lastTry = !canRetry || attempt >= MAX_ATTEMPTS;
      let res: Response;
      try {
        res = await fetch(url, { ...init, headers: { ...(await authHeaders()), ...init.headers } });
      } catch {
        // fetch only rejects on network failure (offline, DNS, CORS), never on HTTP status
        if (lastTry || attempt >= 2) throw new ApiError(UNAVAILABLE, 0);
        markSlow();
        await wait(RETRY_DELAY_MS);
        continue;
      }

      if (res.ok) return res;

      if (RETRY_STATUSES.includes(res.status) && !lastTry) {
        markSlow();
        await wait(RETRY_DELAY_MS);
        continue;
      }

      throw await toError(res);
    }
  });
}

async function toError(res: Response): Promise<ApiError> {
  const text = await res.text();
  let message = `${res.status} ${res.statusText}`;
  let code: string | undefined;
  try {
    const body = JSON.parse(text);
    code = body.code;
    if (body.message) {
      message = body.message;
    } else if (body.errors) {
      message = Object.values(body.errors).flat().join(' ');
    } else if (body.title) {
      message = body.title;
    }
  } catch {
    // Non-JSON 5xx bodies come from the hosting proxy, not the API, so don't show them raw
    if (res.status >= 500) message = UNAVAILABLE;
    else if (text) message = text;
  }
  return new ApiError(message, res.status, code);
}

async function request<T>(url: string, init?: RequestInit): Promise<T> {
  const res = await send(url, {
    ...init,
    headers: { 'Content-Type': 'application/json', ...init?.headers },
  });
  if (res.status === 204) return undefined as T;
  return res.json();
}

function upload<T>(url: string, file: File): Promise<T> {
  const form = new FormData();
  form.append('file', file);
  // No Content-Type header: the browser adds the multipart boundary itself.
  return send(url, { method: 'POST', body: form }).then(res => res.json());
}

/**
 * Files sit behind the same sign-in as everything else, so a plain link cannot fetch
 * them. Download with the caller's token, then hand the bytes to the browser to save.
 */
async function download(url: string, init?: RequestInit): Promise<string> {
  const res = await send(url, init);
  const fileName = fileNameFrom(res.headers.get('Content-Disposition')) ?? 'download';
  const objectUrl = URL.createObjectURL(await res.blob());
  const link = document.createElement('a');
  link.href = objectUrl;
  link.download = fileName;
  document.body.appendChild(link);
  link.click();
  link.remove();
  URL.revokeObjectURL(objectUrl);
  return fileName;
}

function fileNameFrom(disposition: string | null): string | null {
  if (!disposition) return null;
  const encoded = /filename\*=UTF-8''([^;]+)/i.exec(disposition);
  if (encoded) return decodeURIComponent(encoded[1]);
  const plain = /filename="?([^";]+)"?/i.exec(disposition);
  return plain ? plain[1] : null;
}

export interface ExportFilter {
  status?: OrderStatus;
  /** ISO timestamps. "to" is exclusive. */
  from?: string;
  to?: string;
}

export const api = {
  getMe: () => request<Me>(`${BASE}/me`),

  // Products
  getProducts: () => request<Product[]>(`${BASE}/products`),
  getProduct: (id: number) => request<Product>(`${BASE}/products/${id}`),
  createProduct: (dto: CreateProductDto) =>
    request<Product>(`${BASE}/products`, { method: 'POST', body: JSON.stringify(dto) }),
  updateProduct: (id: number, dto: UpdateProductDto) =>
    request<Product>(`${BASE}/products/${id}`, { method: 'PUT', body: JSON.stringify(dto) }),
  getLowStockProducts: () => request<Product[]>(`${BASE}/products/low-stock`),

  // Orders
  getOrders: (status?: OrderStatus) => {
    const url = status ? `${BASE}/orders?status=${status}` : `${BASE}/orders`;
    return request<Order[]>(url);
  },
  getOrder: (id: number) => request<Order>(`${BASE}/orders/${id}`),
  createOrder: (dto: CreateOrderDto) =>
    request<Order>(`${BASE}/orders`, { method: 'POST', body: JSON.stringify(dto) }),
  advanceStatus: (id: number, dto?: UpdateOrderStatusDto) =>
    request<Order>(`${BASE}/orders/${id}/status`, { method: 'PUT', body: JSON.stringify(dto ?? {}) }),
  getOrderHistory: (id: number) =>
    request<StatusHistory[]>(`${BASE}/orders/${id}/history`),

  // Reports
  getProductDemand: (days = 30) =>
    request<ProductDemandRow[]>(`${BASE}/reports/product-demand?days=${days}`),

  // Product imports (CSV files kept in Blob Storage)
  importProducts: (file: File) => upload<ImportResult>(`${BASE}/imports/products`, file),
  getImports: () => request<ImportBatch[]>(`${BASE}/imports`),
  downloadImportFile: (id: number, which: 'original' | 'rejected') =>
    download(`${BASE}/imports/${id}/${which}`),
  downloadImportTemplate: () => download(`${BASE}/imports/template`),

  // Order exports
  exportOrders: (filter: ExportFilter) => {
    const query = new URLSearchParams();
    if (filter.status) query.set('status', filter.status);
    if (filter.from) query.set('from', filter.from);
    if (filter.to) query.set('to', filter.to);
    return download(`${BASE}/exports/orders?${query}`, { method: 'POST' });
  },
  getExports: () => request<ExportFile[]>(`${BASE}/exports`),
  downloadExport: (name: string) => download(`${BASE}/exports/${name}`),

  // Order attachments
  getAttachments: (orderId: number) =>
    request<OrderAttachment[]>(`${BASE}/orders/${orderId}/attachments`),
  uploadAttachment: (orderId: number, file: File) =>
    upload<OrderAttachment>(`${BASE}/orders/${orderId}/attachments`, file),
  downloadAttachment: (orderId: number, id: number) =>
    download(`${BASE}/orders/${orderId}/attachments/${id}`),
  deleteAttachment: (orderId: number, id: number) =>
    request<void>(`${BASE}/orders/${orderId}/attachments/${id}`, { method: 'DELETE' }),
};

export function errorMessage(e: unknown, fallback: string): string {
  return e instanceof Error ? e.message : fallback;
}

export function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
}
