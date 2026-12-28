# Staff access: granting and revoking roles

**When:** a staff member joins, changes job, or leaves; or a role must be removed at once (suspected compromise).
**Owner:** access administrators (the Administrator role). Every change needs **two** of them (maker-checker).

Background: ADR 0008, ADR 0022, `docs/architecture/security.md`.

## Roles
Code checks permissions, never role names. A role is a bundle of permissions (`Modules.Access`, `StaffRoles`):

| Role | Permissions |
|---|---|
| Operations | `orders.read`, `bookings.review.resolve`, `payments.read`, `payments.review.resolve`, `refunds.request`, `outbox.read` and `outbox.replay` (list and replay undelivered messages, ADR 0040; no second approver, see [outbox dead letters](outbox-dead-letters.md)), `customers.read` (BO-1: find orders by a traveller's surname; the results show our ids, never names) |
| Privacy | `orders.read`, `personal-data.legal-hold` (place a hold, request its release) |
| Legal | `orders.read`, `personal-data.legal-hold.approve` (approve or reject a release, ADR 0026) |
| Finance | `orders.read`, `payments.read`, `refunds.approve` (approve or reject a refund, ADR 0027), `pricing.read`, `pricing.approve` (approve or reject a pricing change, ADR 0038) |
| Commercial | `pricing.read`, `pricing.propose` (propose or withdraw markup and service-fee rules, ADR 0038; no order access). See [pricing rules](pricing-rules.md) |
| Administrator | all, including `access.grants.read`, `access.grants.request` and `access.grants.approve`, and the staff directory's own `access.staff.read` (names and emails, PII) and `access.staff.manage` (set an Amadeus sign) |

## Signing in (admin-web)
- Staff sign in through admin-web's **Sign in**. The Api runs the sign-in with the staff tenant and sets a session cookie; the browser never holds a token (ADR 0023).
- A session ends after 30 minutes without activity, 8 hours after sign-in, or at **Sign out**. Sign-out ends our session only, not the Entra session.
- A refused sign-in (no MFA, not a staff account) comes back as "Sign-in did not complete". The reason is in the `StaffTokenRefused` security event.
- **Local development only:** with `Authentication:StaffSession:DevelopmentSignIn` = `true`, `POST /api/admin/v1/session/development-sign-in` with `{ "objectId": "<lowercase GUID>" }` and the header `X-TB-Staff-Csrf: 1` signs in without a tenant. Roles still come from `Access:RoleAssignments`, which is keyed by object id only: signing in as a real colleague's object id gives their configured roles, so use synthetic ids locally. The Api refuses to start with this setting outside Development, and refuses a Development-issued session outside Development.
  - **From the apps:** in a dev server build (`npx ng serve`), admin-web's **Sign in** uses this stand-in as the local test staff member `0c0de000-0000-4000-8000-0000000000a1`. Give it a role locally, for example `Access__RoleAssignments__0__ObjectId=0c0de000-0000-4000-8000-0000000000a1` and `Access__RoleAssignments__0__Roles__0=Operations`; maker-checker steps need a second account: **Sign in as the second local staff member** signs in as `0c0de000-0000-4000-8000-0000000000a2`; give it, for example, `Access__RoleAssignments__1__ObjectId=0c0de000-0000-4000-8000-0000000000a2` and `Access__RoleAssignments__1__Roles__0=Finance` to approve refunds (or use the POST above). customer-web's **Sign in** likewise uses `POST /api/v1/session/development-sign-in` (`Authentication:CustomerSession:DevelopmentSignIn` = `true`) as the local test customer `0c0de000-0000-4000-8000-00000000c001`: the same customer, and trips, every time. When the Api does not offer the stand-in (404), the buttons start the tenant's sign-in as in production builds.

## Staff directory (BO-1)
- **What it holds.** Each staff member's display name and email, taken from the sign-in claims (`name`, and `email`, or else `preferred_username` when it is an address), and their Amadeus sign. Name and email are PII: shown in the directory (`GET /api/admin/v1/access/staff`, `access.staff.read`: not implied by `access.grants.read`) and as the actor name on order timelines (`orders.read`), never in logs, events, audit summaries or the timeline itself (which keeps `staff:{id}`). A sign-in without one of the claims keeps the stored value.
- **Tenant set-up.** The admin-web sign-in asks for the `openid`, `profile` and `email` scopes. Entra issues `email` only as an **optional claim**: add it to the admin-web app registration's ID token (Token configuration, Add optional claim, ID, `email`). Staff tokens for tooling carry the claims only if the tenant issues them in access tokens. Until then the directory falls back to `preferred_username` when it contains '@', otherwise the email stays empty.
- **Local development.** The Development sign-in records a synthetic profile: "Local staff a1" and `a1@staff.test.invalid` for `...00a1` (the last two characters of the object id).
- **Set an Amadeus sign.** An Administrator (`access.staff.manage`: a direct write, so not implied by the maker permission `access.grants.request`), in tooling: `PUT /api/admin/v1/access/staff/{staffId}/amadeus-sign` with `{ "sign": "AB12", "reason": "<ticket reference>" }` (2 to 8 letters or digits, stored upper-case; omit `sign` to clear it). The sign is unique among staff: 409 `amadeus-sign-taken` names no one, so check the directory. Setting the sign a member already has changes nothing and audits nothing; every change is audited as `access.staff.amadeus-sign.set` with the old and new sign and the reason (never the name or email). No maker-checker: it grants no access.
- **When someone leaves.** Revoke their roles (below). Until the automatic step (BO-5), remove their name and email by hand after the leaver ticket closes: a DBA runs, in the `access` schema of that environment only, `UPDATE access.StaffMembers SET DisplayName = NULL, Email = NULL, AmadeusSign = NULL WHERE Id = '<staff id>'`, with the ticket. The staff id stays: timelines and audit entries refer to it. Their next sign-in, if any, records the profile again.

## Grant or revoke a role
In admin-web, **Staff access** does the same: **Request a change**, then a second administrator opens **Decide** on the waiting request. The API calls below are for tooling.

1. **Request:** `POST /api/admin/v1/access/role-changes` with `{ "objectId": "<the person's Entra object id>", "role": "Operations", "action": "Grant" | "Revoke", "reason": "<ticket reference>" }`.
   - The object id comes from the Entra admin portal (user, then Object ID), as a lowercase GUID.
   - You cannot request a change to your own access.
   - A role granted by configuration is changed there, not here (`granted-by-configuration`).
2. **Approve:** a **different** administrator approves it with `POST /api/admin/v1/access/role-changes/{requestId}/decision` and `{ "approve": true, "reason": "<ticket reference>" }`. Use `false` to reject.
   - Nobody approves their own request, and the account a change concerns never decides on it, either way.
   - A revocation can only be withdrawn (rejected) by its requester, so nobody can veto a removal.
   - A request waits at most 7 days. After that it can only be rejected; request again.
   - A request whose requester has since lost the right to request cannot be approved.
3. **Takes effect:** at the person's next request. Permissions are read on every staff sign-in, so a revocation applies at once.

Pending requests are listed by `GET /api/admin/v1/access/role-changes` (also `?status=Approved|Rejected`). Active grants are listed by `GET /api/admin/v1/access/role-grants`.

## Suspected compromise
1. **First, disable the person's Entra account and revoke their sessions** in the Entra portal. Their tokens stop working at once, whatever roles they hold.
2. Then request the revocation of their roles here, and have a second administrator approve it. This also ends what an admin-web session can do: the session keeps the account only, and permissions are read on every request. Disabling the account in Entra does not end a session that is already open (ADR 0023).
3. If the role comes from configuration, remove it there too.

## Bootstrap and break-glass
`Access:RoleAssignments` (per environment, not a secret) grants roles outside the managed flow. Use it **only** for:
- the first two administrators of an environment;
- an emergency when no second administrator is reachable.

A configuration change is traced by the platform's configuration change log, not by our audit, so record the reason in the change ticket. Move bootstrap administrators to managed grants once two administrators exist.

## Audit
Every request and decision is in `access.AuditEntries`:
- actions `access.role-change.request`, `access.role-change.approve` and `access.role-change.reject`;
- the target `role-change:{requestId}`;
- the actor `staff:{id}`.

Refusals by the API are security events:
- `StaffAuthorizationDenied` for a 403 on a permission;
- `StaffTokenRefused` for a 401;
- `RoleChangeRefused` for a maker-checker refusal (a self-request, a self-approval, or a revocation someone else tried to withdraw).

## Do NOT
- Do not edit `access.RoleGrants` or `access.RoleChangeRequests` in the database. That skips maker-checker and the audit.
- Do not share an administrator account so one person can approve their own request.
