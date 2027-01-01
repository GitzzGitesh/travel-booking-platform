import { Routes } from '@angular/router';
import { staffWith } from './staff-session';

export const routes: Routes = [
  {
    path: '',
    pathMatch: 'full',
    title: 'Travel booking operations',
    loadComponent: () => import('./home/home').then((m) => m.Home),
  },
  {
    path: 'orders',
    title: 'Booking queues · Travel booking operations',
    canActivate: [staffWith('orders.read')],
    loadComponent: () => import('./orders/order-queue').then((m) => m.OrderQueue),
  },
  {
    // BO-1: before orders/:orderId, so 'search' is never taken for an order id.
    path: 'orders/search',
    title: 'Find orders · Travel booking operations',
    canActivate: [staffWith('orders.read')],
    loadComponent: () => import('./orders/order-search').then((m) => m.OrderSearch),
  },
  {
    path: 'orders/:orderId',
    title: 'Order · Travel booking operations',
    canActivate: [staffWith('orders.read')],
    loadComponent: () => import('./orders/order-detail').then((m) => m.OrderDetail),
  },
  {
    path: 'payments/attempt-limit-reviews',
    title: 'Payment attempt reviews · Travel booking operations',
    canActivate: [staffWith('payments.read')],
    loadComponent: () =>
      import('./payments/attempt-limit-reviews').then((m) => m.AttemptLimitReviews),
  },
  {
    path: 'payments/:attemptId',
    title: 'Payment · Travel booking operations',
    canActivate: [staffWith('payments.read')],
    loadComponent: () => import('./payments/payment-detail').then((m) => m.PaymentDetail),
  },
  {
    path: 'access',
    title: 'Staff access · Travel booking operations',
    canActivate: [staffWith('access.grants.read')],
    loadComponent: () => import('./access/staff-access').then((m) => m.StaffAccess),
  },
  {
    path: 'staff',
    title: 'Staff directory · Travel booking operations',
    canActivate: [staffWith('access.staff.read')],
    loadComponent: () => import('./access/staff-directory').then((m) => m.StaffDirectory),
  },
  {
    path: 'legal-hold-releases',
    title: 'Legal-hold releases · Travel booking operations',
    canActivate: [staffWith('personal-data.legal-hold.approve')],
    loadComponent: () => import('./legal/legal-hold-releases').then((m) => m.LegalHoldReleases),
  },
  {
    path: 'refund-cases',
    title: 'Refunds to approve · Travel booking operations',
    canActivate: [staffWith('refunds.approve')],
    loadComponent: () => import('./refunds/refund-approvals').then((m) => m.RefundApprovals),
  },
  {
    path: 'cancellation-requests',
    title: 'Cancellation requests · Travel booking operations',
    canActivate: [staffWith('refunds.request')],
    loadComponent: () =>
      import('./cancellations/cancellation-requests').then((m) => m.CancellationRequests),
  },
  {
    path: 'pricing',
    title: 'Pricing rules · Travel booking operations',
    canActivate: [staffWith('pricing.read')],
    loadComponent: () => import('./pricing/pricing-rules').then((m) => m.PricingRules),
  },
  {
    path: 'promo-codes',
    title: 'Promo codes · Travel booking operations',
    canActivate: [staffWith('pricing.read')],
    loadComponent: () => import('./pricing/promo-codes').then((m) => m.PromoCodes),
  },
  {
    path: 'outbox',
    title: 'Undelivered messages · Travel booking operations',
    canActivate: [staffWith('outbox.read')],
    loadComponent: () =>
      import('./operations/outbox-dead-letters').then((m) => m.OutboxDeadLetters),
  },
  { path: '**', redirectTo: '' },
];
