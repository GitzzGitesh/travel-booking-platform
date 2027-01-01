# 0057. Optional frequent-flyer number and company invoice details

- **Status:** Accepted (2027-01-01, Claude, delegated: product owner's request of 2027-01-01). The wording of the privacy notice and any legal tax invoice wait for counsel (Q25, Q35).
- **Date:** 2027-01-01
- **Deciders:** Product owner (asked for both fields)
- **Related:** extends [0020](0020-customer-identity-traveller-data-and-retention.md); changes the Q9 answer, which left frequent-flyer numbers out of the MVP; [0053](0053-trip-documents-pdf-and-customer-resend.md) (receipt).

## Context

The product owner asked for an optional frequent-flyer number for each traveller, and a "GST invoice" box with a company name, tax number, address and state. Both are personal data, or may be for a sole trader.

## Decision

1. **Both are optional and belong to the order's travellers** (Customers module, schema `customers`). Nothing is copied to the customer's account.
2. **Frequent flyer:** the airline's two-character code and a number of 4 to 20 letters and digits, both or neither. It goes to the supplier with the booking. An adapter that cannot send it books without it; it is never a reason to refuse.
3. **Invoice details:** company name, tax number and address, and an optional state or region. The API calls it `invoice` and `taxId`, because the tax differs by country. The page says "GST / tax invoice".
4. **We do not issue a tax invoice.** The details are printed on the payment receipt in the travel documents, and the page says that it is not an official GST invoice.
5. **They follow the travellers' data:** the same access checks, redacted in logs and text, and removed when the travellers are anonymised (ADR 0020).
6. Other modules read the invoice details only through `IOrderInvoiceDetails`; only Orders may (architecture test).

## Consequences

**Positive**
- No data is collected unless the customer gives it, and it leaves with the rest of their data.

**Negative / trade-offs**
- The privacy notice must name both (Q25).
- A receipt already downloaded keeps the company's name after we have removed it.

## Alternatives considered

| Option | Why not chosen |
|---|---|
| A numbered GST invoice | Needs a registered seller, tax rates, numbering and counsel; none exist (Q35) |
| Keep them on the account for next time | More personal data, with its own consent and retention; nobody asked for it |
